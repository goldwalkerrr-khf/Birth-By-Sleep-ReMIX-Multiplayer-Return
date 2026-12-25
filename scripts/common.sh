# Shared helpers for MirageNet's Linux and Steam Deck scripts (install.sh, uninstall.sh); sourced, not run.
# Experimental. Needs bash 4.4 or later and coreutils (od, sha256sum, cp, mv, rm, mkdir, date); nothing else.
# It mirrors scripts/common.ps1: same game names, same supported build, same install record (MirageNet/install.json)
# and the same rules for config backups, so either platform's uninstaller can read the other's record.
# shellcheck shell=bash disable=SC2034  # results go to globals that the sourcing scripts read

GAME_EXE_NAME='KINGDOM HEARTS Birth by Sleep FINAL MIX.exe'
GAME_FOLDER_NAME='KINGDOM HEARTS -HD 1.5+2.5 ReMIX-'
CONFIG_NAME="$GAME_EXE_NAME.config"

# The supported game build: the Steam exe of July 2024 (Steam buildid 15194255). These two values must equal
# Addresses.PeTimeDateStamp and Addresses.PeSizeOfImage in src/Game/Addresses.cs; tools/test-install.sh checks that.
SUPPORTED_STAMP=$((0x669E3897))
SUPPORTED_SIZE=$((0x111BC000))
SUPPORTED_BUILD_TEXT='the Steam release of July 2024 (Steam buildid 15194255)'

# The one third-party file next to MirageNet.dll: BouncyCastle.Cryptography (MIT), pinned by SHA-256. This must equal
# Dependencies.BouncyCastleDllSha256 in src/Core/Dependencies.cs; tools/test-install.sh checks that.
BC_DLL_NAME='BouncyCastle.Cryptography.dll'
BOUNCYCASTLE_SHA256='4f96977e9c67334742c683410b3a361258219f0d3084a5e0bc10fba96cf23a0d'
# Every BouncyCastle DLL a MirageNet release has shipped (the current pin included; add a pin here when it changes, and
# keep the old ones). A file with one of these hashes next to MirageNet.dll is MirageNet's own, even without a record.
# Same list as $script:BouncyCastlePublishedSha256 in common.ps1; tools/test-install.sh checks that.
BOUNCYCASTLE_PUBLISHED_SHA256=(
    '4f96977e9c67334742c683410b3a361258219f0d3084a5e0bc10fba96cf23a0d'
)

# True when $1 is one of the published pins above.
is_published_bc_pin() {
    local pin
    for pin in "${BOUNCYCASTLE_PUBLISHED_SHA256[@]}"; do [[ $1 == "$pin" ]] && return 0; done
    return 1
}

EXPERIMENTAL_NOTE='Linux, Steam Deck and Proton support is experimental: please report how it went with the "Test result" issue form (https://github.com/goldwalkerrr-khf/MirageNet/issues/new?template=test_result.yml).'

die() { printf 'Error: %s\n' "$*" >&2; exit 1; }
warn() { printf 'Warning: %s\n' "$*" >&2; }

# Prints a script's comment header (the lines after "#!" up to the first line that isn't a comment), for --help.
print_header() {
    local line first=1
    while IFS= read -r line; do
        if ((first)); then first=0; continue; fi
        if [[ $line != '#'* ]]; then break; fi
        line=${line#\#}
        printf '%s\n' "${line# }"
    done < "$1"
}

# --- Files -------------------------------------------------------------------------------------------------------

# The unsigned little-endian number of $3 bytes (1 to 4) at offset $2 of file $1.
read_le() {
    local v=0 i b
    local -a bytes
    read -r -a bytes < <(od -An -v -tu1 -j "$2" -N "$3" -- "$1")
    ((${#bytes[@]} == $3)) || return 1
    for ((i = $3 - 1; i >= 0; i--)); do b=${bytes[i]}; v=$((v * 256 + b)); done
    printf '%s\n' "$v"
}

# Reads the build fingerprint from an exe's PE header, like Get-ExeBuild: TimeDateStamp (PE header + 8) and
# SizeOfImage (optional header + 56, the optional header starting at PE header + 24). Sets EXE_STAMP, EXE_SIZE,
# EXE_SUPPORTED (1 or 0) and EXE_TEXT; returns 1 if the file isn't a PE image.
read_exe_build() {
    local f=$1 len pe sig
    EXE_STAMP='' EXE_SIZE='' EXE_SUPPORTED=0 EXE_TEXT=''
    [[ -f $f && -r $f ]] || return 1
    len=$(wc -c < "$f") || return 1
    ((len >= 0x40)) || return 1
    [[ $(read_le "$f" 0 2) == $((0x5A4D)) ]] || return 1                  # 'MZ'
    pe=$(read_le "$f" $((0x3C)) 4) || return 1                            # e_lfanew
    ((pe >= 0x40 && pe < 0x80000000 && pe + 24 + 60 <= len)) || return 1
    sig=$(read_le "$f" "$pe" 4) || return 1
    ((sig == 0x00004550)) || return 1                                     # 'PE\0\0'
    EXE_STAMP=$(read_le "$f" $((pe + 8)) 4) || return 1
    EXE_SIZE=$(read_le "$f" $((pe + 24 + 56)) 4) || return 1
    if ((EXE_STAMP == SUPPORTED_STAMP && EXE_SIZE == SUPPORTED_SIZE)); then EXE_SUPPORTED=1; fi
    printf -v EXE_TEXT 'timestamp 0x%08X, image size 0x%08X' "$EXE_STAMP" "$EXE_SIZE"
}

# A string from a Windows version resource (for example ProductVersion, which build.ps1 sets to the build id, or
# OriginalFilename): the UTF-16 key, its padding, then the UTF-16 value. Only plain ASCII values are read.
version_string() {
    local hex key=$2 key_hex='' unit before rest value='' c i
    hex=$(od -An -v -tx1 -- "$1" | tr -d ' \n') || return 1
    for ((i = 0; i < ${#key}; i++)); do printf -v unit '%02x00' "'${key:i:1}"; key_hex+=$unit; done
    key_hex+='0000'
    before=${hex%%"$key_hex"*}
    [[ $before != "$hex" ]] && ((${#before} % 2 == 0)) || return 1
    rest=${hex:$((${#before} + ${#key_hex}))}
    while [[ ${rest:0:4} == 0000 ]]; do rest=${rest:4}; done
    while [[ ${#rest} -ge 4 && ${rest:0:4} != 0000 ]]; do
        unit=${rest:0:4}
        rest=${rest:4}
        [[ ${unit:2:2} == 00 && ${unit:0:2} > 1f && ${unit:0:2} < 7f ]] || return 1
        printf -v c '%b' "\\x${unit:0:2}"
        value+=$c
    done
    [[ -n $value ]] || return 1
    printf '%s\n' "$value"
}

# The SHA-256 of a file, lower case (read from stdin, so no file name escaping gets in the way).
sha256_of() {
    local h
    h=$(sha256sum < "$1") || return 1
    printf '%s\n' "${h%% *}"
}

# Copies a file into place without leaving a half-written file behind, like Copy-FileSafely: first to a temporary
# name in the target folder, checked against the source, then renamed over the target in one step.
copy_safely() {
    local src=$1 dst=$2 tmp
    tmp="$2.miragenet-tmp"
    rm -f -- "$tmp"
    if ! cp -- "$src" "$tmp"; then
        rm -f -- "$tmp"
        die "Copying to $dst failed. Nothing was replaced."
    fi
    if [[ $(sha256_of "$tmp") != "$(sha256_of "$src")" ]]; then
        rm -f -- "$tmp"
        die "Copying to $dst failed (the copy differs from the original). Nothing was replaced."
    fi
    mv -f -- "$tmp" "$dst"
}

# True for a config backup name the installer makes ("<exe>.config.bak-yyyyMMdd-HHmmss", with "-2", "-3"... when that
# name is taken), a plain name in the game folder; the same rule as Test-BackupName. Anything else read from an
# install record (a path, "..") is refused, so a damaged or edited record can't make the uninstaller move a file from
# elsewhere.
valid_backup_name() {
    local name=$1 rest
    [[ -n $name && $name == "$CONFIG_NAME.bak-"* ]] || return 1
    rest=${name#"$CONFIG_NAME.bak-"}
    [[ $rest =~ ^[0-9]{8}-[0-9]{6}(-[0-9]+)?$ ]]
}

# True if the file is MirageNet's loader config (it names MirageNet.Loader; any case, as Select-String).
is_mirage_config() {
    local text
    [[ -f $1 ]] || return 1
    text=$(< "$1") || return 1
    [[ ${text,,} == *miragenet.loader* ]]
}

# The parent process id of process $1 (from /proc/<pid>/stat), or nothing.
parent_pid() {
    local s
    { read -r s < "/proc/$1/stat"; } 2> /dev/null || return 1
    s=${s##*) }      # after the command name, which may hold spaces and parentheses
    s=${s#* }        # the state
    printf '%s\n' "${s%% *}"
}

# True while a process runs whose command line has the game exe as one of its arguments (the exe's name, or a path
# ending in it, with / or \; any case), as the game has under Proton. This script and the processes that started it
# (a shell whose command mentions the game, for example) don't count.
game_running() {
    local f pid a p name=${GAME_EXE_NAME,,}
    local -A skip=()
    p=$$
    while [[ -n $p && $p != 0 && -z ${skip[$p]:-} ]]; do
        skip[$p]=1
        p=$(parent_pid "$p") || break
    done
    if [[ -n ${BASHPID:-} ]]; then skip[$BASHPID]=1; fi
    for f in /proc/[0-9]*/cmdline; do
        pid=${f#/proc/}
        pid=${pid%/cmdline}
        [[ -z ${skip[$pid]:-} ]] || continue
        {
            while IFS= read -r -d '' a || [[ -n $a ]]; do
                a=${a,,}
                if [[ $a == "$name" || $a == *"/$name" || $a == *"\\$name" ]]; then return 0; fi
            done < "$f"
        } 2> /dev/null || true
    done
    return 1
}

# --- The install record (JSON) -----------------------------------------------------------------------------------

# A JSON string literal for $1, or null when $1 is empty.
json_str() {
    local s=$1 out='' c i
    if [[ -z $s ]]; then printf 'null'; return; fi
    s=${s//\\/\\\\}
    s=${s//\"/\\\"}
    if [[ $s == *[[:cntrl:]]* ]]; then
        for ((i = 0; i < ${#s}; i++)); do
            c=${s:i:1}
            if [[ $c == [[:cntrl:]] ]]; then printf -v c '\\u%04x' "'$c"; fi
            out+=$c
        done
        s=$out
    fi
    printf '"%s"' "$s"
}

# Undoes JSON string escapes (\uXXXX only for ASCII; anything else becomes '?').
json_unescape() {
    local s=$1 out='' c code
    while [[ $s == *\\* ]]; do
        out+=${s%%\\*}
        s=${s#*\\}
        c=${s:0:1}
        s=${s:1}
        case $c in
            b) out+=$'\b' ;;
            f) out+=$'\f' ;;
            n) out+=$'\n' ;;
            r) out+=$'\r' ;;
            t) out+=$'\t' ;;
            u)
                code=${s:0:4}
                s=${s:4}
                if [[ $code =~ ^00[0-7][0-9a-fA-F]$ ]]; then printf -v c '%b' "\\x${code:2:2}"; out+=$c; else out+='?'; fi
                ;;
            *) out+=$c ;;
        esac
    done
    printf '%s' "$out$s"
}

# The string value of "key" in a flat piece of JSON: sets JSON_VALUE and returns 0, or returns 1 for null or missing.
json_get() {
    local text=$1 re
    JSON_VALUE=''
    re='"'"$2"'"[[:space:]]*:[[:space:]]*(null|"(([^"\\]|\\.)*)")'
    [[ $text =~ $re ]] || return 1
    [[ ${BASH_REMATCH[1]} != null ]] || return 1
    JSON_VALUE=$(json_unescape "${BASH_REMATCH[2]}")
}

# Reads an install record (written by install.sh or install.ps1, either JSON layout). Sets MANIFEST_OK (1 or 0),
# MANIFEST_BACKUP, MANIFEST_DLL_SHA, MANIFEST_BC_SHA, MANIFEST_CONFIG_SHA, MANIFEST_VERSION and MANIFEST_BUILD (empty
# when absent), and MANIFEST_BC_PRE (1 when the BouncyCastle entry is marked preExisting, else 0).
# An unreadable record is reported and ignored, as Read-InstallManifest does.
read_manifest() {
    local f=$1 text files obj path sha re_files re_obj re_pre
    MANIFEST_OK=0 MANIFEST_BACKUP='' MANIFEST_DLL_SHA='' MANIFEST_BC_SHA='' MANIFEST_CONFIG_SHA='' MANIFEST_VERSION='' MANIFEST_BUILD=''
    MANIFEST_BC_PRE=0
    [[ -f $f ]] || return 0
    if ! text=$(< "$f"); then warn "Ignoring an unreadable install record: $f"; return 0; fi
    text=${text#$'\xef\xbb\xbf'}
    text=${text//[$'\r\n\t']/ }
    if ! [[ $text =~ ^[[:space:]]*\{.*\}[[:space:]]*$ ]]; then warn "Ignoring an unreadable install record: $f"; return 0; fi
    MANIFEST_OK=1
    if json_get "$text" configBackup; then MANIFEST_BACKUP=$JSON_VALUE; fi
    if json_get "$text" version; then MANIFEST_VERSION=$JSON_VALUE; fi
    if json_get "$text" buildId; then MANIFEST_BUILD=$JSON_VALUE; fi
    re_files='"files"[[:space:]]*:[[:space:]]*\[([^]]*)\]'
    re_obj='\{([^{}]*)\}'
    [[ $text =~ $re_files ]] || return 0
    files=${BASH_REMATCH[1]}
    while [[ $files =~ $re_obj ]]; do
        obj=${BASH_REMATCH[1]}
        files=${files#*"${BASH_REMATCH[0]}"}
        json_get "$obj" path || continue
        path=$JSON_VALUE
        json_get "$obj" sha256 || continue
        sha=${JSON_VALUE,,}
        if [[ $path == MirageNet.dll ]]; then MANIFEST_DLL_SHA=$sha; fi
        if [[ $path == "$BC_DLL_NAME" ]]; then
            MANIFEST_BC_SHA=$sha
            re_pre='"preExisting"[[:space:]]*:[[:space:]]*true'
            if [[ $obj =~ $re_pre ]]; then MANIFEST_BC_PRE=1; fi
        fi
        if [[ $path == "$CONFIG_NAME" ]]; then MANIFEST_CONFIG_SHA=$sha; fi
    done
    return 0
}

# --- Finding the game --------------------------------------------------------------------------------------------

# The library folders listed in the text of a Steam libraryfolders.vdf, one per line, in file order; the same parse as
# Get-SteamLibraryPaths. Steam writes each library as "path" "<folder>" inside a numbered block, with backslashes and
# quotes escaped by a backslash; older versions wrote "<number>" "<folder>" at the top level instead.
vdf_library_paths() {
    local s=$1 depth=0 key='' have_key=0 tok out c re='^"(([^"\\]|\\.)*)"'
    while [[ -n $s ]]; do
        s=${s#"${s%%[![:space:]]*}"}
        [[ -n $s ]] || break
        c=${s:0:1}
        if [[ $c == '{' ]]; then depth=$((depth + 1)); have_key=0; s=${s:1}; continue; fi
        if [[ $c == '}' ]]; then depth=$((depth - 1)); have_key=0; s=${s:1}; continue; fi
        if ! [[ $s =~ $re ]]; then s=${s:1}; continue; fi
        tok=${BASH_REMATCH[1]}
        s=${s:${#BASH_REMATCH[0]}}
        out=''
        while [[ $tok == *\\* ]]; do out+=${tok%%\\*}; tok=${tok#*\\}; out+=${tok:0:1}; tok=${tok:1}; done
        tok=$out$tok
        if ((have_key == 0)); then key=$tok; have_key=1; continue; fi
        if [[ ${key,,} == path ]] || { ((depth == 1)) && [[ $key =~ ^[0-9]+$ ]]; }; then printf '%s\n' "$tok"; fi
        have_key=0
    done
}

# The Steam folders searched: --steam-root or MIRAGENET_STEAM_ROOT if given (the tests use a fake one), otherwise the
# native install (~/.steam/steam, ~/.local/share/Steam) and the Flatpak one.
steam_roots() {
    if [[ -n ${STEAM_ROOT_OVERRIDE:-} ]]; then printf '%s\n' "$STEAM_ROOT_OVERRIDE"; return; fi
    printf '%s\n' "$HOME/.steam/steam" "$HOME/.local/share/Steam" "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"
}

# The game folders in a Steam root's own library and in every library its steamapps/libraryfolders.vdf lists (which
# covers a Steam Deck's SD card), one per line. Only folders that hold the game exe count.
game_candidates_in_root() {
    local root=$1 vdf lib text
    local -a libs
    [[ -n $root && -d $root ]] || return 0
    libs=("$root")
    vdf="$root/steamapps/libraryfolders.vdf"
    if [[ -f $vdf && -r $vdf ]]; then
        text=$(< "$vdf") || text=''
        while IFS= read -r lib; do [[ -n $lib ]] && libs+=("$lib"); done < <(vdf_library_paths "$text")
    fi
    for lib in "${libs[@]}"; do
        if [[ -f "$lib/steamapps/common/$GAME_FOLDER_NAME/$GAME_EXE_NAME" ]]; then
            printf '%s\n' "$lib/steamapps/common/$GAME_FOLDER_NAME"
        fi
    done
}

# Every game folder found, each once (by its real path), in this order: MIRAGENET_GAME_DIR, the folder two levels
# above $1 (a repository kept inside the game folder), then the Steam libraries. Sets the array CANDIDATES.
collect_candidates() {
    local repo=${1:-} c real root
    local -a raw=()
    local -A seen=()
    CANDIDATES=()
    if [[ -n ${MIRAGENET_GAME_DIR:-} ]]; then raw+=("$MIRAGENET_GAME_DIR"); fi
    if [[ -n $repo ]]; then raw+=("$repo/../.."); fi
    while IFS= read -r root; do
        while IFS= read -r c; do raw+=("$c"); done < <(game_candidates_in_root "$root")
    done < <(steam_roots)
    for c in ${raw[@]+"${raw[@]}"}; do
        [[ -f $c/$GAME_EXE_NAME ]] || continue
        real=$(cd -P -- "$c" 2> /dev/null && pwd -P) || continue
        [[ -z ${seen[$real]:-} ]] || continue
        seen[$real]=1
        CANDIDATES+=("$real")
    done
}

# Sets GAME_DIR: $1 if given (it must hold the exe), otherwise the first candidate found.
find_game_dir() {
    local explicit=$1 repo=${2:-}
    if [[ -n $explicit ]]; then
        [[ -e $explicit/$GAME_EXE_NAME ]] || die "'$explicit' does not contain '$GAME_EXE_NAME'. Pass the folder that holds the game exe."
        GAME_DIR=$(cd -P -- "$explicit" && pwd -P) || die "Can't open '$explicit'."
        return 0
    fi
    collect_candidates "$repo"
    ((${#CANDIDATES[@]} > 0)) || die "Could not find '$GAME_EXE_NAME'. Pass --game-dir <game folder> or set MIRAGENET_GAME_DIR."
    GAME_DIR=${CANDIDATES[0]}
}

# --- The guided mode ---------------------------------------------------------------------------------------------

# True when a script should run the guided mode: started without any argument ($1 is the argument count) in a
# terminal where someone can answer. Never in CI, and never with input or output redirected.
use_guided() {
    (($1 == 0)) && [[ -t 0 && -t 1 ]] && [[ -z ${CI:-}${GITHUB_ACTIONS:-}${TF_BUILD:-} ]]
}

# Prints the question and reads one answer into ANSWER (trimmed); returns 1 when there is no more input.
ask() {
    printf '%s ' "$1"
    ANSWER=''
    IFS= read -r ANSWER || [[ -n $ANSWER ]] || { echo; return 1; }
    ANSWER=${ANSWER%$'\r'}
    ANSWER=${ANSWER#"${ANSWER%%[![:space:]]*}"}
    ANSWER=${ANSWER%"${ANSWER##*[![:space:]]}"}
}

# The game folder for the guided mode, in SELECTED: the one found, a choice among several, or one typed in. Returns 1
# to quit.
select_game_dir() {
    local n i try a
    SELECTED=''
    collect_candidates "${1:-}"
    n=${#CANDIDATES[@]}
    if ((n == 1)); then
        echo "Game folder: ${CANDIDATES[0]}"
        SELECTED=${CANDIDATES[0]}
        return 0
    fi
    if ((n > 1)); then
        echo 'The game is in more than one place:'
        for ((i = 0; i < n; i++)); do printf '  %d  %s\n' $((i + 1)) "${CANDIDATES[i]}"; done
        for ((try = 0; try < 5; try++)); do
            ask "Which one? (1-$n, or Enter to quit):" || return 1
            a=$ANSWER
            [[ -n $a && $a != [qQ] ]] || return 1
            if [[ $a =~ ^[0-9]{1,6}$ ]] && ((10#$a >= 1 && 10#$a <= n)); then
                SELECTED=${CANDIDATES[10#$a - 1]}
                return 0
            fi
            echo "Please type a number from 1 to $n."
        done
        return 1
    fi
    echo 'The game was not found in your Steam libraries.'
    echo 'In Steam: right-click the game > Manage > Browse local files shows its folder.'
    for ((try = 0; try < 5; try++)); do
        ask "Paste the game folder (the one holding $GAME_EXE_NAME), or press Enter to quit:" || return 1
        a=$ANSWER
        if [[ $a == \"*\" || $a == \'*\' ]]; then a=${a:1:${#a}-2}; fi
        a=${a//\\ / }
        # shellcheck disable=SC2088  # a typed "~/..." is expanded here on purpose
        if [[ $a == '~' || $a == '~/'* ]]; then a=$HOME${a:1}; fi
        [[ -n $a ]] || return 1
        if [[ -f $a/$GAME_EXE_NAME ]]; then
            SELECTED=$(cd -P -- "$a" && pwd -P) || return 1
            return 0
        fi
        echo "That folder does not hold $GAME_EXE_NAME."
    done
    return 1
}

# "Check only": the exe build and whether MirageNet is installed.
show_game_check() {
    local dir=$1
    if read_exe_build "$dir/$GAME_EXE_NAME"; then
        if ((EXE_SUPPORTED)); then echo "Game exe: the supported build ($EXE_TEXT)."
        else echo "Game exe: not the supported build ($EXE_TEXT); MirageNet supports $SUPPORTED_BUILD_TEXT."; fi
    else
        echo 'Game exe: not a readable Windows executable.'
    fi
    read_manifest "$dir/MirageNet/install.json"
    if ((MANIFEST_OK)); then echo "MirageNet is installed (version ${MANIFEST_VERSION:-unknown}, build ${MANIFEST_BUILD:-unknown})."
    elif [[ -e $dir/MirageNet.dll ]]; then echo 'MirageNet.dll is there, but without an install record (installed by hand?).'
    else echo 'MirageNet is not installed.'; fi
}

# The guided mode (install.sh or uninstall.sh started with no arguments in a terminal): a menu, the game folder found
# through Steam (a choice if there are several, a typed folder if there are none), the plan (--what-if), then a yes/no
# question before anything changes. $1 is the scripts folder, $2 the repository or package root. Enter alone takes $3 in
# the menu (1 for install.sh, 2 for uninstall.sh) and means yes to installing, no to uninstalling.
guided_main() {
    local scripts=$1 repo=$2 default=${3:-1} choice='' try run
    echo 'MirageNet (Birth by Sleep multiplayer)'
    echo "$EXPERIMENTAL_NOTE"
    echo
    echo '  1  Install or update'
    echo '  2  Uninstall'
    echo '  3  Check only (changes nothing)'
    echo '  Q  Quit'
    for ((try = 0; try < 5; try++)); do
        ask "Press Enter for $default, or type 1, 2, 3 or Q:" || return 0
        ANSWER=${ANSWER:-$default}
        case ${ANSWER^^} in
            1 | 2 | 3) choice=$ANSWER; break ;;
            Q) return 0 ;;
            *) echo 'Please type 1, 2, 3 or Q.' ;;
        esac
    done
    [[ -n $choice ]] || return 0
    if ! select_game_dir "$repo"; then echo 'Nothing was changed.'; return 0; fi
    echo
    if [[ $choice == 3 ]]; then
        show_game_check "$SELECTED"
        echo
        echo 'What installing would do:'
        "$BASH" "$scripts/install.sh" --game-dir "$SELECTED" --what-if || true
        return 0
    fi
    run=install.sh
    if [[ $choice == 2 ]]; then run=uninstall.sh; fi
    echo 'The plan:'
    if ! "$BASH" "$scripts/$run" --game-dir "$SELECTED" --what-if; then echo 'Nothing was changed.'; return 0; fi
    echo
    if [[ $choice == 2 ]]; then ask 'Uninstall now? [y/N]' || ANSWER=n
    elif ask 'Install now? Press Enter for yes, n for no [Y/n]'; then ANSWER=${ANSWER:-y}
    else ANSWER=n; fi
    if [[ ${ANSWER,,} != y && ${ANSWER,,} != yes ]]; then echo 'Nothing was changed.'; return 0; fi
    echo
    "$BASH" "$scripts/$run" --game-dir "$SELECTED" || true
}
