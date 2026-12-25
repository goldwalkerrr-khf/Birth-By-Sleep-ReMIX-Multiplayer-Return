#!/usr/bin/env bash
# Install round-trip test for scripts/install.sh and scripts/uninstall.sh (Linux and Steam Deck, experimental), run
# against FAKE game folders and FAKE Steam roots that this script creates: each game folder holds a dummy "exe" that
# is only a synthetic PE header with the supported (or a wrong) timestamp and image size, and the package holds a
# dummy MirageNet.dll and a dummy BouncyCastle.Cryptography.dll (the package's copies of common.sh and common.ps1 pin
# the dummy's SHA-256 instead of the real one). No game files are needed or touched, nothing is built or downloaded,
# and every script runs with a fake HOME, so the real ~/.steam is never read.
#   tools/test-install.sh                  run every case
#   tools/test-install.sh --work-dir DIR   work in DIR, which must not exist yet (default: a new temp folder)
#   tools/test-install.sh --keep           keep the work folder for inspection
# With pwsh on the PATH, it also installs with one platform's scripts and uninstalls with the other's. With
# util-linux's script, it also checks that a terminal gets the guided menu. Exit code 0 = all checks passed.
# shellcheck disable=SC2016,SC2329  # single-quoted bash -c and pwsh code; cases run through run_case
set -uo pipefail
export LC_ALL=C

REPO=$(cd -P -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)
WORK=''
KEEP=0
while (($#)); do
    case $1 in
        --work-dir) WORK=${2:-}; shift 2 ;;
        --keep) KEEP=1; shift ;;
        *) echo "Unknown option: $1" >&2; exit 2 ;;
    esac
done
if [[ -z $WORK ]]; then WORK=$(mktemp -d "${TMPDIR:-/tmp}/miragenet-test-install.XXXXXXXX") || exit 2
elif [[ -e $WORK ]]; then echo "The work folder $WORK already exists; pass a new one." >&2; exit 2
else mkdir -p -- "$WORK" || exit 2; fi
WORK=$(cd -P -- "$WORK" && pwd -P)

# The scripts' helpers, for the unit cases. Their die() exits, so anything that may fail runs in a subshell.
# shellcheck source=scripts/common.sh
. "$REPO/scripts/common.sh"

# Nothing from the real environment: a fake HOME (no Steam in it unless a case makes one), no overrides, no CI flag
# (the no-prompt cases clear it themselves anyway).
export HOME="$WORK/home"
mkdir -p -- "$HOME"
unset MIRAGENET_GAME_DIR MIRAGENET_STEAM_ROOT

FAILED=0
PASSED=0
# check <description> <status: 0 = passed> [detail shown on failure]
check() {
    if [[ $2 == 0 ]]; then PASSED=$((PASSED + 1)); else FAILED=$((FAILED + 1)); printf '    FAIL: %s %s\n' "$1" "${3:-}"; fi
}
run_case() {
    local before=$FAILED
    echo "- $1"
    "$2"
    if ((FAILED == before)); then echo '    ok'; fi
}

# Runs a script with bash, no input; sets OUT (stdout and stderr) and RC.
run() {
    OUT=$("$BASH" "$@" < /dev/null 2>&1)
    RC=$?
}

zeros() { head -c "$1" /dev/zero; }
le16() { local b; printf -v b '\\x%02x\\x%02x' $(($1 & 255)) $(($1 >> 8 & 255)); printf '%b' "$b"; }
le32() {
    local b
    printf -v b '\\x%02x\\x%02x\\x%02x\\x%02x' $(($1 & 255)) $(($1 >> 8 & 255)) $(($1 >> 16 & 255)) $(($1 >> 24 & 255))
    printf '%b' "$b"
}
utf16() { local s=$1 i; for ((i = 0; i < ${#s}; i++)); do printf '%s\0' "${s:i:1}"; done; }

# A dummy exe: an MZ stub pointing (e_lfanew at 0x3C) to a PE header with the given TimeDateStamp (PE + 8) and
# SizeOfImage (PE + 24 + 56). Nothing else in it; the same bytes as New-FakeExe in tools/test-install.ps1.
new_fake_exe() {
    {
        printf 'MZ'; zeros 58; le32 $((0x80)); zeros 64
        printf 'PE\0\0'; le16 $((0x8664)); zeros 2; le32 "$2"; zeros 8; le16 $((0xF0)); zeros 2
        le16 $((0x20B)); zeros 54; le32 "$3"; zeros 300
    } > "$1"
}

# A dummy MirageNet.dll: an MZ stub plus the two version-resource strings the scripts read (OriginalFilename and
# ProductVersion, which build.ps1 sets to the build id), stored as UTF-16 like a real version resource.
new_fake_dll() {
    {
        printf 'MZ'; zeros 62
        utf16 'OriginalFilename'; zeros 2; utf16 "${3:-MirageNet.dll}"; zeros 4
        utf16 'ProductVersion'; zeros 2; utf16 "$2"; zeros 2; zeros 64
    } > "$1"
}

# The supported build, read from the mod's own sources (src/Game/Addresses.cs).
addresses=$(< "$REPO/src/Game/Addresses.cs")
STAMP_HEX=''
SIZE_HEX=''
[[ $addresses =~ PeTimeDateStamp[[:space:]]*=[[:space:]]*0x([0-9A-Fa-f]+) ]] && STAMP_HEX=${BASH_REMATCH[1]}
[[ $addresses =~ PeSizeOfImage[[:space:]]*=[[:space:]]*0x([0-9A-Fa-f]+) ]] && SIZE_HEX=${BASH_REMATCH[1]}
GOOD_STAMP=$((16#${STAMP_HEX:-0}))
GOOD_SIZE=$((16#${SIZE_HEX:-0}))

GAME_COUNT=0
# A new fake game folder under the work folder, printed; optional stamp and size.
new_game() {
    GAME_COUNT=$((GAME_COUNT + 1))
    local g="$WORK/game$GAME_COUNT"
    mkdir -- "$g"
    new_fake_exe "$g/$GAME_EXE_NAME" "${1:-$GOOD_STAMP}" "${2:-$GOOD_SIZE}"
    G=$g
}

# Every file and folder under a folder, with the files' SHA-256, one per line.
snapshot() {
    local base=$1 p rel
    (
        shopt -s globstar dotglob nullglob
        for p in "$base"/**; do
            [[ $p == "$base/" || $p == "$base" ]] && continue
            rel=${p#"$base"}
            if [[ -d $p && ! -L $p ]]; then echo "$rel/"; else echo "$rel $(sha256_of "$p")"; fi
        done
    )
}
only_exe() { [[ $(snapshot "$1") == "/$GAME_EXE_NAME $(sha256_of "$1/$GAME_EXE_NAME")" ]]; }
count_of() { local t=$1 n=0; while [[ $t == *"$2"* ]]; do t=${t#*"$2"}; n=$((n + 1)); done; echo "$n"; }

# The pinned BouncyCastle DLL hash, from the mod's own sources (src/Core/Dependencies.cs).
deps_cs=$(< "$REPO/src/Core/Dependencies.cs")
BC_PIN=''
[[ $deps_cs =~ BouncyCastleDllSha256[[:space:]]*=[[:space:]]*\"([0-9a-f]{64})\" ]] && BC_PIN=${BASH_REMATCH[1]}
BC_NAME='BouncyCastle.Cryptography.dll'

# The package: what the release ZIP holds (scripts/ plus the three files and VERSION.txt at the root), with dummy
# DLLs. The real pin is replaced by the dummy BouncyCastle DLL's hash in the package's own copies of the helpers.
PKG="$WORK/package"
mkdir -p -- "$PKG/scripts"
for f in common.sh install.sh uninstall.sh common.ps1 install.ps1 uninstall.ps1; do
    [[ -f $REPO/scripts/$f ]] && cp -- "$REPO/scripts/$f" "$PKG/scripts/$f"
done
BUILD_ID='0a1b2c3d4e5f'
new_fake_dll "$PKG/MirageNet.dll" "$BUILD_ID"
new_fake_dll "$PKG/$BC_NAME" '2.7.0' "$BC_NAME"
BC_HASH=$(sha256_of "$PKG/$BC_NAME")
if [[ -n $BC_PIN ]]; then
    for f in common.sh common.ps1; do
        [[ -f $PKG/scripts/$f ]] && sed -i "s/$BC_PIN/$BC_HASH/" "$PKG/scripts/$f"
    done
fi
cp -- "$REPO/loader/$CONFIG_NAME" "$PKG/$CONFIG_NAME"
printf '0.0.0-test\r\n' > "$PKG/VERSION.txt"
INSTALL="$PKG/scripts/install.sh"
UNINSTALL="$PKG/scripts/uninstall.sh"
DLL_HASH=$(sha256_of "$PKG/MirageNet.dll")
CONFIG_HASH=$(sha256_of "$PKG/$CONFIG_NAME")
FOREIGN=$'<?xml version="1.0"?>\r\n<configuration><!-- another mod\'s settings --></configuration>\r\n'
manifest_of() { cat -- "$1/MirageNet/install.json" 2> /dev/null; }

case_build_constants() {
    [[ -n $STAMP_HEX && -n $SIZE_HEX ]]; check 'Addresses.cs constants found' $?
    ((GOOD_STAMP == SUPPORTED_STAMP)); check 'TimeDateStamp' $? "(Addresses.cs 0x$STAMP_HEX)"
    ((GOOD_SIZE == SUPPORTED_SIZE)); check 'SizeOfImage' $? "(Addresses.cs 0x$SIZE_HEX)"
    new_game
    read_exe_build "$G/$GAME_EXE_NAME" && ((EXE_SUPPORTED)); check 'the fake exe reads as the supported build' $? "$EXE_TEXT"
    [[ $(version_string "$PKG/MirageNet.dll" ProductVersion) == "$BUILD_ID" ]]; check 'the build id is read from the DLL' $?
    [[ $(version_string "$PKG/MirageNet.dll" OriginalFilename) == MirageNet.dll ]]; check 'the DLL name is read from the DLL' $?
    ! version_string "$G/$GAME_EXE_NAME" ProductVersion > /dev/null; check 'no version string in a file without one' $?
    [[ -n $BC_PIN ]]; check 'BouncyCastle pin found in Dependencies.cs' $?
    [[ ${BOUNCYCASTLE_SHA256:-} == "$BC_PIN" ]]; check 'scripts/common.sh pins the same BouncyCastle DLL' $? "(${BOUNCYCASTLE_SHA256:-unset})"
    grep -q "^\$script:BouncyCastleSha256 = '$BC_PIN'" "$REPO/scripts/common.ps1"; check 'scripts/common.ps1 pins the same BouncyCastle DLL' $?
    is_published_bc_pin "$BC_PIN"; check 'the current pin is in the published list' $?
    local sh_list ps_list
    sh_list=$(sed -n '/^BOUNCYCASTLE_PUBLISHED_SHA256=(/,/^)/p' "$REPO/scripts/common.sh" | grep -oE '[0-9a-f]{64}' | sort)
    ps_list=$(sed -n '/^\$script:BouncyCastlePublishedSha256 = @(/,/^)/p' "$REPO/scripts/common.ps1" | grep -oE '[0-9a-f]{64}' | sort)
    [[ -n $sh_list && $sh_list == "$ps_list" ]]; check 'common.sh and common.ps1 list the same published pins' $? "($sh_list / $ps_list)"
    if [[ -f $REPO/bin/MirageNet.dll ]] && command -v pwsh > /dev/null; then
        local want
        want=$(MN_FILE="$REPO/bin/MirageNet.dll" pwsh -NoProfile -NonInteractive -Command '[System.Diagnostics.FileVersionInfo]::GetVersionInfo($env:MN_FILE).ProductVersion' 2> /dev/null)
        [[ -n $want && $(version_string "$REPO/bin/MirageNet.dll" ProductVersion) == "$want" ]]; check 'the build id of the real bin/MirageNet.dll matches .NET' $? "('$want')"
    fi
}

case_backup_names() {
    local stamp='20240101-000000' n
    for n in "$CONFIG_NAME.bak-$stamp" "$CONFIG_NAME.bak-$stamp-2" "$CONFIG_NAME.bak-$stamp-15"; do
        valid_backup_name "$n"; check "accepts '$n'" $?
    done
    for n in '' "../$CONFIG_NAME.bak-$stamp" "sub/$CONFIG_NAME.bak-$stamp" "sub\\$CONFIG_NAME.bak-$stamp" \
        "/tmp/$CONFIG_NAME.bak-$stamp" "C:\\$CONFIG_NAME.bak-$stamp" "$CONFIG_NAME.bak-2024" "$CONFIG_NAME.bak-$stamp-" \
        "$CONFIG_NAME.bak-$stamp/../x" "other.exe.config.bak-$stamp" "$CONFIG_NAME.bak-$stamp.txt" \
        "$CONFIG_NAME.bak-$stamp"$'\n'"x"; do
        ! valid_backup_name "$n"; check "refuses '$n'" $?
    done
}

case_vdf() {
    local text old out
    text=$'"libraryfolders"\n{\n\t"0"\n\t{\n\t\t"path"\t\t"C:\\\\Program Files (x86)\\\\Steam"\n'
    text+=$'\t\t"label"\t\t"path"\n\t\t"apps"\n\t\t{\n\t\t\t"2552430"\t\t"123"\n\t\t}\n\t}\n'
    text+=$'\t"1" { "path" "D:\\\\Games\\\\My \\"Steam\\" Library" "contentid" "9" }\n'
    text+=$'\t"2"\n\t{\n\t\t"path"\t\t"/run/media/mmcblk0p1"\n\t}\n}\n'
    out=$(vdf_library_paths "$text")
    [[ $out == $'C:\\Program Files (x86)\\Steam\nD:\\Games\\My "Steam" Library\n/run/media/mmcblk0p1' ]]
    check 'three libraries, escapes undone, a "path" value ignored' $? "[$out]"
    old=$'"LibraryFolders"\n{\n\t"TimeNextStatsReport"\t\t"1700000000"\n\t"ContentStatsID"\t\t"-1"\n\t"1"\t\t"E:\\\\SteamLibrary"\n}\n'
    out=$(vdf_library_paths "$old")
    [[ $out == 'E:\SteamLibrary' ]]; check 'the old format (numbered keys)' $? "[$out]"
    [[ -z $(vdf_library_paths '') ]]; check 'empty text: no libraries' $?
    [[ -z $(vdf_library_paths 'path = /home/steam') ]]; check 'not a vdf: no libraries' $?
}

# A Steam root with its own library and the game in the named libraries (paths relative to the work folder), plus a
# libraryfolders.vdf listing the root and every library given.
fake_steam() {
    local root=$1 lib vdf i=1
    shift
    mkdir -p -- "$root/steamapps"
    vdf=$'"libraryfolders"\n{\n\t"0"\n\t{\n\t\t"path"\t\t"'"$root"$'"\n\t}\n'
    for lib in "$@"; do
        vdf+=$'\t"'"$i"$'"\n\t{\n\t\t"path"\t\t"'"${lib%%:*}"$'"\n\t\t"label"\t\t""\n\t}\n'
        i=$((i + 1))
        if [[ $lib == *:game ]]; then
            mkdir -p -- "${lib%%:*}/steamapps/common/$GAME_FOLDER_NAME"
            new_fake_exe "${lib%%:*}/steamapps/common/$GAME_FOLDER_NAME/$GAME_EXE_NAME" "$GOOD_STAMP" "$GOOD_SIZE"
        fi
    done
    printf '%s}\n' "$vdf" > "$root/steamapps/libraryfolders.vdf"
}

case_discovery() {
    local h="$WORK/home-discovery" native flat liba libb out want
    native="$h/.local/share/Steam"
    flat="$h/.var/app/com.valvesoftware.Steam/.local/share/Steam"
    liba="$WORK/discovery/LibA"
    libb="$WORK/discovery/SD card"
    fake_steam "$native" "$liba:game" "$libb:game" "$WORK/discovery/unplugged"
    mkdir -p -- "$h/.steam" "$flat/steamapps/common/$GAME_FOLDER_NAME"
    ln -s -- "$native" "$h/.steam/steam"
    new_fake_exe "$flat/steamapps/common/$GAME_FOLDER_NAME/$GAME_EXE_NAME" "$GOOD_STAMP" "$GOOD_SIZE"
    want="$liba/steamapps/common/$GAME_FOLDER_NAME"$'\n'"$libb/steamapps/common/$GAME_FOLDER_NAME"$'\n'"$flat/steamapps/common/$GAME_FOLDER_NAME"
    out=$(HOME=$h STEAM_ROOT_OVERRIDE='' collect_candidates '' && printf '%s\n' "${CANDIDATES[@]}")
    [[ $out == "$want" ]]; check 'every library of the native and Flatpak roots, each once' $? "[$out]"
    out=$(HOME=$h STEAM_ROOT_OVERRIDE=$flat collect_candidates '' && printf '%s\n' "${CANDIDATES[@]}")
    [[ $out == "$flat/steamapps/common/$GAME_FOLDER_NAME" ]]; check 'a Steam root override searches only that root' $? "[$out]"
    out=$(HOME="$WORK/home-empty" STEAM_ROOT_OVERRIDE='' collect_candidates '' && printf '%s' "${CANDIDATES[@]+x}")
    [[ -z $out ]]; check 'no Steam: no candidates' $? "[$out]"

    local first="$liba/steamapps/common/$GAME_FOLDER_NAME"
    OUT=$(HOME=$h "$BASH" "$INSTALL" --what-if --steam-root "$flat" < /dev/null 2>&1)
    [[ $OUT == *"$flat/steamapps/common/$GAME_FOLDER_NAME"* ]]; check '--steam-root is used' $? "$OUT"
    OUT=$(HOME=$h MIRAGENET_STEAM_ROOT="$WORK/no-steam-here" "$BASH" "$INSTALL" --what-if < /dev/null 2>&1)
    [[ $OUT == *'Could not find'*'--game-dir'* ]]; check 'MIRAGENET_STEAM_ROOT is used, and a miss says how to pass the folder' $? "$OUT"
    OUT=$(HOME=$h "$BASH" "$INSTALL" < /dev/null 2>&1)
    [[ -f $first/MirageNet.dll && ! -e $libb/steamapps/common/$GAME_FOLDER_NAME/MirageNet.dll ]]
    check 'without arguments or a terminal it installs into the first game found' $? "$OUT"
    OUT=$(HOME=$h "$BASH" "$UNINSTALL" < /dev/null 2>&1)
    only_exe "$first"; check 'and uninstall finds it again' $? "$OUT"
}

case_install_record() {
    local m
    new_game
    run "$INSTALL" --game-dir "$G"
    check 'install succeeds' "$RC" "$OUT"
    [[ $(sha256_of "$G/MirageNet.dll") == "$DLL_HASH" ]]; check 'MirageNet.dll installed' $?
    [[ $(sha256_of "$G/$CONFIG_NAME") == "$CONFIG_HASH" ]]; check 'config installed' $?
    [[ -f $G/$BC_NAME && $(sha256_of "$G/$BC_NAME") == "$BC_HASH" ]]; check 'BouncyCastle installed' $?
    [[ $(snapshot "$G") != *miragenet-tmp* ]]; check 'no temporary files left' $?
    [[ $(snapshot "$G") != *.bak-* ]]; check 'no backup made' $?
    m=$(manifest_of "$G")
    [[ $m =~ \"format\":\ 1, ]]; check 'record format' $? "$m"
    read_manifest "$G/MirageNet/install.json"
    ((MANIFEST_OK)); check 'record reads back' $?
    [[ $MANIFEST_DLL_SHA == "$DLL_HASH" ]]; check 'record has the DLL hash' $?
    [[ $MANIFEST_CONFIG_SHA == "$CONFIG_HASH" ]]; check 'record has the config hash' $?
    [[ ${MANIFEST_BC_SHA:-} == "$BC_HASH" ]]; check 'record has the BouncyCastle hash' $? "(${MANIFEST_BC_SHA:-})"
    [[ $(count_of "$m" '"path"') == 3 ]]; check 'record lists three files' $? "$m"
    [[ $MANIFEST_BUILD == "$BUILD_ID" ]]; check 'record has the build id' $? "($MANIFEST_BUILD)"
    [[ $MANIFEST_VERSION == 0.0.0-test && $m == *'"installedFrom": "release package"'* ]]; check 'record says release package' $? "$m"
    [[ $m == *'"configBackup": null'* ]]; check 'record has no backup' $?
    [[ $m =~ \"installedAt\":\ \"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z\" ]]; check 'record has the install time' $? "$m"
    printf -v want '"timeDateStamp": "0x%08X"' "$GOOD_STAMP"
    [[ $m == *"$want"* && $m == *'"supported": true'* ]]; check 'record has the exe build' $? "$m"
    [[ $m != *"$WORK"* ]]; check 'record holds no full paths' $?
    [[ $OUT == *'experimental'*'Test result'* ]]; check 'says Linux support is experimental, with the issue form' $? "$OUT"
}

case_reinstall() {
    new_game
    run "$INSTALL" --game-dir "$G"; local r1=$RC
    run "$INSTALL" --game-dir "$G"
    ((r1 == 0 && RC == 0)); check 'both installs succeed' $? "$OUT"
    [[ $(snapshot "$G") != *.bak-* ]]; check 'no backup of our own config' $?
    run "$UNINSTALL" --game-dir "$G"
    check 'uninstall succeeds' "$RC" "$OUT"
    only_exe "$G"; check 'only the exe is left' $? "$(snapshot "$G")"
    [[ $OUT == *'as it was before MirageNet was installed'* ]]; check 'summary says the folder is as before' $? "$OUT"
}

case_foreign_config() {
    local before bak
    new_game
    printf '%s' "$FOREIGN" > "$G/$CONFIG_NAME"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    check 'install succeeds' "$RC" "$OUT"
    local -a baks=("$G/$CONFIG_NAME".bak-*)
    ((${#baks[@]} == 1)) && [[ -f ${baks[0]} ]]; check 'one backup made' $? "${baks[*]}"
    bak=${baks[0]##*/}
    valid_backup_name "$bak"; check 'the backup name is one the uninstallers accept' $? "$bak"
    [[ $(sha256_of "${baks[0]}") == "$(printf '%s' "$FOREIGN" | sha256sum | cut -c1-64)" ]]; check 'backup holds the foreign config' $?
    read_manifest "$G/MirageNet/install.json"
    [[ $MANIFEST_BACKUP == "$bak" ]]; check 'backup recorded' $? "($MANIFEST_BACKUP)"
    [[ $(sha256_of "$G/$CONFIG_NAME") == "$CONFIG_HASH" ]]; check 'config is now MirageNet'"'"'s' $?
    run "$INSTALL" --game-dir "$G"
    read_manifest "$G/MirageNet/install.json"
    ((RC == 0)) && [[ $MANIFEST_BACKUP == "$bak" ]]; check 'a reinstall keeps the backup recorded' $? "$OUT"
    run "$UNINSTALL" --game-dir "$G"
    check 'uninstall succeeds' "$RC" "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'folder is back as before' $? "$(snapshot "$G")"
    [[ $OUT == *'Restored:'* ]]; check 'summary names the restore' $? "$OUT"
}

case_outside_backup() {
    local outside m
    new_game
    run "$INSTALL" --game-dir "$G"
    check 'install succeeds' "$RC" "$OUT"
    outside="$WORK/outside-${G##*/}.txt"
    printf 'not a config' > "$outside"
    m=$(manifest_of "$G")
    printf '%s\n' "${m/\"configBackup\": null/\"configBackup\": \"..\/outside-${G##*/}.txt\"}" > "$G/MirageNet/install.json"
    run "$UNINSTALL" --game-dir "$G"
    check 'uninstall succeeds' "$RC" "$OUT"
    [[ -f $outside && $(< "$outside") == 'not a config' ]]; check 'the outside file is untouched' $?
    [[ ! -e $G/$CONFIG_NAME ]]; check 'no config was put in place' $?
    [[ $OUT == *'not a backup name the installer makes'* ]]; check 'says why' $? "$OUT"
    rm -f -- "$outside"
}

case_collision_backup() {
    local before bak renamed m
    new_game
    printf '%s' "$FOREIGN" > "$G/$CONFIG_NAME"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    local -a baks=("$G/$CONFIG_NAME".bak-*)
    bak=${baks[0]##*/}
    renamed="$CONFIG_NAME.bak-20240101-000000-2"
    mv -- "${baks[0]}" "$G/$renamed"
    m=$(manifest_of "$G")
    printf '%s\n' "${m/\"configBackup\": \"$bak\"/\"configBackup\": \"$renamed\"}" > "$G/MirageNet/install.json"
    run "$UNINSTALL" --game-dir "$G"
    ((RC == 0)) && [[ $OUT == *'Restored:'* ]]; check 'a "-2" backup is restored' $? "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'folder is back as before' $? "$(snapshot "$G")"
}

case_lost_record() {
    local before bak m
    new_game
    printf '%s' "$FOREIGN" > "$G/$CONFIG_NAME"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    local -a baks=("$G/$CONFIG_NAME".bak-*)
    bak=${baks[0]##*/}
    mv -- "$G/MirageNet" "$WORK/moved-data-${G##*/}"
    run "$INSTALL" --game-dir "$G"
    check 'a reinstall without the MirageNet folder succeeds' "$RC" "$OUT"
    read_manifest "$G/MirageNet/install.json"
    [[ $MANIFEST_BACKUP == "$bak" ]]; check 'the earlier backup is recorded again' $? "($MANIFEST_BACKUP) $OUT"
    local -a baks2=("$G/$CONFIG_NAME".bak-*)
    ((${#baks2[@]} == 1)); check 'no second backup made' $? "${baks2[*]}"
    run "$UNINSTALL" --game-dir "$G"
    ((RC == 0)) && [[ $OUT == *'Restored:'* ]]; check 'uninstall restores it' $? "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'folder is back as before' $? "$(snapshot "$G")"
    # A record that doesn't name the backup (as an earlier version's reinstall left it): the backup is listed as kept,
    # and the summary doesn't say the folder is as before. An older backup is there too: --restore-backup restores
    # only the newest, so only that one gets the hint, and a dry run (the record stays) gives none.
    local old hint
    new_game
    printf '%s' "$FOREIGN" > "$G/$CONFIG_NAME"
    old="$CONFIG_NAME.bak-20200101-000000"
    printf '%s' "$FOREIGN" > "$G/$old"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    local -a baks3=("$G/$CONFIG_NAME".bak-*)
    bak=${baks3[${#baks3[@]} - 1]##*/}
    [[ $bak != "$old" ]]; check 'install made a new backup next to the older one' $? "${baks3[*]}"
    m=$(manifest_of "$G")
    printf '%s\n' "${m/\"configBackup\": \"$bak\"/\"configBackup\": null}" > "$G/MirageNet/install.json"
    hint='not restored; run uninstall.sh --restore-backup to restore it)'
    run "$UNINSTALL" --game-dir "$G" --what-if
    ((RC == 0)) && [[ $OUT != *--restore-backup* ]]; check 'a dry run gives no --restore-backup hint' $? "$OUT"
    run "$UNINSTALL" --game-dir "$G"
    ((RC == 0)) && [[ -f $G/$bak && $OUT =~ Kept:\ +"$bak" ]]; check 'an unrecorded backup is listed as kept' $? "$OUT"
    [[ $OUT =~ Kept:\ +"$old" ]]; check 'the older unrecorded backup is listed as kept too' $? "$OUT"
    [[ $OUT != *'as it was before'* ]]; check 'the summary does not say the folder is as before' $? "$OUT"
    [[ $OUT == *"$bak (backup the install record doesn't name, $hint"* ]]; check 'says how to restore the newest one' $? "$OUT"
    [[ $OUT != *"$old (backup the install record doesn't name, $hint"* ]]; check 'no hint for the older one' $? "$OUT"
    run "$UNINSTALL" --game-dir "$G" --restore-backup
    ((RC == 0)) && [[ $(snapshot "$G") == "$before" ]]; check '--restore-backup then restores it' $? "$OUT $(snapshot "$G")"
}

case_what_if() {
    local before installed
    new_game
    printf '%s' "$FOREIGN" > "$G/$CONFIG_NAME"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G" --what-if
    check 'install --what-if succeeds' "$RC" "$OUT"
    [[ $OUT == *'What if: back up'* && $OUT == *'What if: add MirageNet.dll'* && $OUT == *"What if: add $BC_NAME"* ]]; check 'install --what-if lists the changes' $? "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'install --what-if changed nothing' $?
    run "$INSTALL" --game-dir "$G"
    installed=$(snapshot "$G")
    run "$UNINSTALL" --game-dir "$G" --what-if --purge
    check 'uninstall --what-if succeeds' "$RC" "$OUT"
    [[ $OUT == *'What if: remove MirageNet.dll'* && $OUT == *"What if: remove $BC_NAME"* && $OUT == *'What if: restore'* ]]; check 'uninstall --what-if lists the changes' $? "$OUT"
    [[ $(snapshot "$G") == "$installed" ]]; check 'uninstall --what-if changed nothing' $?
}

case_wrong_build() {
    local before
    new_game $((GOOD_STAMP + 1)) "$GOOD_SIZE"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    ((RC != 0)); check 'refused' $?
    [[ $OUT == *15194255* && $OUT == *'July 2024'* && $OUT == *Epic* && $OUT == *--force* ]]; check 'message names the supported build and --force' $? "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'nothing changed' $?
    run "$INSTALL" --game-dir "$G" --force
    ((RC == 0)) && [[ -f $G/MirageNet.dll ]]; check '--force installs' $? "$OUT"
    [[ $(manifest_of "$G") == *'"supported": false'* ]]; check 'record marks the exe unsupported' $?
    new_game
    printf 'not an exe' > "$G/$GAME_EXE_NAME"
    run "$INSTALL" --game-dir "$G"
    ((RC != 0)); check 'a file that is not an exe is refused' $? "$OUT"
    run "$INSTALL" --game-dir "$G" --force
    ((RC == 0)) && [[ $(manifest_of "$G") == *'"gameExe": null'* ]]; check '--force on it records no exe build' $? "$OUT"
    mkdir -p -- "$WORK/no-game-here"
    run "$INSTALL" --game-dir "$WORK/no-game-here"
    ((RC != 0)) && [[ $OUT == *'does not contain'* ]]; check 'a folder without the exe is refused' $? "$OUT"
    run "$INSTALL" --no-such-option
    ((RC != 0)) && [[ $OUT == *'Unknown option'* ]]; check 'an unknown option is refused' $? "$OUT"
}

case_changed_dll() {
    new_game
    run "$INSTALL" --game-dir "$G"
    printf 'x' >> "$G/MirageNet.dll"
    run "$UNINSTALL" --game-dir "$G"
    check 'uninstall succeeds' "$RC" "$OUT"
    [[ -f $G/MirageNet.dll ]]; check 'DLL kept' $?
    [[ ! -e $G/$CONFIG_NAME ]]; check 'config removed' $?
    [[ $OUT =~ Kept:\ +MirageNet.dll ]]; check 'summary names the kept DLL' $? "$OUT"
    [[ $OUT != *'as it was before'* ]]; check 'no "as before" claim' $? "$OUT"
}

case_changed_bc() {
    new_game
    run "$INSTALL" --game-dir "$G"
    printf 'x' >> "$G/$BC_NAME"
    run "$UNINSTALL" --game-dir "$G"
    check 'uninstall succeeds' "$RC" "$OUT"
    [[ -f $G/$BC_NAME ]]; check 'BouncyCastle kept' $?
    [[ ! -e $G/MirageNet.dll ]]; check 'MirageNet.dll removed' $?
    [[ $OUT =~ Kept:\ +BouncyCastle.Cryptography.dll ]]; check 'summary names the kept DLL' $? "$OUT"
    [[ $OUT != *'as it was before'* ]]; check 'no "as before" claim' $? "$OUT"
    # A record from an older install, without a BouncyCastle entry: the file is not MirageNet's, so it stays.
    new_game
    run "$INSTALL" --game-dir "$G"
    ps51_record "$DLL_HASH" "$CONFIG_HASH" '' | sed 's/"configBackup":  ""/"configBackup":  null/' > "$G/MirageNet/install.json"
    run "$UNINSTALL" --game-dir "$G"
    ((RC == 0)) && [[ -f $G/$BC_NAME && $OUT =~ Kept:\ +BouncyCastle.Cryptography.dll ]]; check 'an unrecorded BouncyCastle DLL is kept' $? "$OUT"
}

case_existing_bc() {
    local before rec
    # A different BouncyCastle DLL already in the game folder (another mod's): the install stops, nothing changes.
    new_game
    printf 'another mod copy' > "$G/$BC_NAME"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    ((RC != 0)) && [[ $OUT == *'already there'* && $OUT == *'Nothing was changed'* ]]; check 'a different existing DLL stops the install' $? "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'nothing changed, the other DLL not overwritten' $?
    # The pinned DLL already there: kept, recorded as pre-existing, through a reinstall, and left by uninstall.
    new_game
    cp -- "$PKG/$BC_NAME" "$G/$BC_NAME"
    run "$INSTALL" --game-dir "$G"
    check 'install over the pinned DLL succeeds' "$RC" "$OUT"
    rec=$(manifest_of "$G")
    [[ $rec =~ \"preExisting\"[[:space:]]*:[[:space:]]*true ]]; check 'the record marks it pre-existing' $? "$rec"
    run "$INSTALL" --game-dir "$G"
    check 'reinstall succeeds' "$RC" "$OUT"
    rec=$(manifest_of "$G")
    [[ $rec =~ \"preExisting\"[[:space:]]*:[[:space:]]*true ]]; check 'the mark survives the reinstall' $? "$rec"
    run "$UNINSTALL" --game-dir "$G"
    check 'uninstall succeeds' "$RC" "$OUT"
    [[ -f $G/$BC_NAME && $(sha256_of "$G/$BC_NAME") == "$BC_HASH" ]]; check 'the pre-existing DLL is left' $?
    [[ ! -e $G/MirageNet.dll ]]; check 'MirageNet.dll removed' $?
    [[ $OUT =~ Kept:\ +BouncyCastle.Cryptography.dll ]]; check 'summary names the kept DLL' $? "$OUT"
}

case_hand_install_bc() {
    local rec old_pkg="$WORK/package-old-pin" old_hash
    # A hand install (INSTALL.txt step b: MirageNet.dll and the pinned BouncyCastle DLL copied, no record), then the
    # install script: the file is one of MirageNet's published pins, so it is MirageNet's own, recorded without
    # preExisting, and uninstall removes it.
    new_game
    cp -- "$PKG/MirageNet.dll" "$PKG/$BC_NAME" "$G/"
    run "$INSTALL" --game-dir "$G"
    check 'install over a hand install succeeds' "$RC" "$OUT"
    rec=$(manifest_of "$G")
    [[ ! $rec =~ preExisting ]]; check 'the hand-installed DLL is recorded as MirageNet'"'"'s own' $? "$rec"
    run "$UNINSTALL" --game-dir "$G"
    [[ ! -e $G/$BC_NAME && ! -e $G/MirageNet.dll ]]; check 'uninstall removes both DLLs' $? "$OUT"
    # A hand install of an older release whose pin is in the published list: replaced by the current pin.
    mkdir -- "$old_pkg"
    cp -R -- "$PKG/scripts" "$old_pkg/scripts"
    cp -- "$PKG/MirageNet.dll" "$PKG/$BC_NAME" "$PKG/$CONFIG_NAME" "$PKG/VERSION.txt" "$old_pkg/"
    new_game
    cp -- "$PKG/MirageNet.dll" "$G/"
    printf 'an older release pin' > "$G/$BC_NAME"
    old_hash=$(sha256_of "$G/$BC_NAME")
    sed -i "/^BOUNCYCASTLE_PUBLISHED_SHA256=(/a\\    '$old_hash'" "$old_pkg/scripts/common.sh"
    run "$old_pkg/scripts/install.sh" --game-dir "$G"
    check 'install over an older hand install (a published pin) succeeds' "$RC" "$OUT"
    [[ $(sha256_of "$G/$BC_NAME") == "$BC_HASH" ]]; check 'the old pin is replaced by the new one' $?
    rec=$(manifest_of "$G")
    [[ ! $rec =~ preExisting ]]; check 'and recorded as MirageNet'"'"'s own' $? "$rec"
    # An upgrade from a scripted install of an older release (its record lists the old pin, the file matches it):
    # replaced as well.
    new_game
    run "$INSTALL" --game-dir "$G"
    printf 'an older release pin' > "$G/$BC_NAME"
    sed -i "s/$BC_HASH/$(sha256_of "$G/$BC_NAME")/" "$G/MirageNet/install.json"
    run "$INSTALL" --game-dir "$G"
    check 'upgrade over an older pin succeeds' "$RC" "$OUT"
    [[ $(sha256_of "$G/$BC_NAME") == "$BC_HASH" ]]; check 'the upgrade replaces the old pin' $?
}

case_foreign_bc_with_mirage() {
    local before
    # MirageNet.dll there (a hand install) next to another mod's BouncyCastle DLL (not a published pin): the install
    # stops and changes nothing; the other DLL is neither overwritten nor moved.
    new_game
    cp -- "$PKG/MirageNet.dll" "$G/"
    printf 'another mod copy' > "$G/$BC_NAME"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    ((RC != 0)) && [[ $OUT == *'already there'* && $OUT == *'Nothing was changed'* ]]; check 'MirageNet.dll and a foreign DLL: the install stops' $? "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'nothing changed' $?
    # An install record from before BouncyCastle (no entry for it) and another mod's DLL: the same.
    new_game
    run "$INSTALL" --game-dir "$G"
    ps51_record "$DLL_HASH" "$CONFIG_HASH" '' | sed 's/"configBackup":  ""/"configBackup":  null/' > "$G/MirageNet/install.json"
    printf 'another mod copy' > "$G/$BC_NAME"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    ((RC != 0)) && [[ $OUT == *'already there'* && $OUT == *'Nothing was changed'* ]]; check 'an old record without the DLL and a foreign DLL: the install stops' $? "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'nothing changed' $?
    # The record lists the DLL as MirageNet's, but the file has changed since: the same.
    new_game
    run "$INSTALL" --game-dir "$G"
    printf 'x' >> "$G/$BC_NAME"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    ((RC != 0)) && [[ $OUT == *'already there'* && $OUT == *'Nothing was changed'* ]]; check 'a recorded DLL whose hash changed: the install stops' $? "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'nothing changed' $?
    # Without MirageNet.dll and without a record: another mod's file stops the install.
    new_game
    printf 'an older release pin' > "$G/$BC_NAME"
    run "$INSTALL" --game-dir "$G"
    ((RC != 0)) && [[ $OUT == *'already there'* ]]; check 'a foreign DLL without MirageNet still stops the install' $? "$OUT"
}

case_package_without_bc() {
    local broken="$WORK/package-no-bc" before
    mkdir -- "$broken"
    cp -R -- "$PKG/scripts" "$broken/scripts"
    cp -- "$PKG/MirageNet.dll" "$PKG/$CONFIG_NAME" "$PKG/VERSION.txt" "$broken/"
    new_game
    before=$(snapshot "$G")
    run "$broken/scripts/install.sh" --game-dir "$G"
    ((RC != 0)) && [[ $OUT == *"$BC_NAME"* ]]; check 'install refused' $? "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'nothing changed' $?
    printf 'not the pinned file' > "$broken/$BC_NAME"
    run "$broken/scripts/install.sh" --game-dir "$G"
    ((RC != 0)) && [[ $OUT == *SHA-256* ]]; check 'a wrong file is refused too' $? "$OUT"
    [[ $(snapshot "$G") == "$before" ]]; check 'still nothing changed' $?
}

case_no_record() {
    local bak="$CONFIG_NAME.bak-20240101-000000" g2
    new_game
    cp -- "$PKG/MirageNet.dll" "$G/MirageNet.dll"
    cp -- "$PKG/$BC_NAME" "$G/$BC_NAME"
    cp -- "$PKG/$CONFIG_NAME" "$G/$CONFIG_NAME"
    printf '%s' "$FOREIGN" > "$G/$bak"
    run "$UNINSTALL" --game-dir "$G"
    check 'uninstall succeeds' "$RC" "$OUT"
    [[ ! -e $G/MirageNet.dll ]]; check 'MirageNet DLL removed' $? "$OUT"
    [[ ! -e $G/$BC_NAME ]]; check 'the pinned BouncyCastle DLL removed' $? "$OUT"
    [[ ! -e $G/$CONFIG_NAME ]]; check 'loader config removed' $?
    [[ -f $G/$bak && $OUT == *--restore-backup* ]]; check 'backup not restored without --restore-backup, and said so' $? "$OUT"
    run "$UNINSTALL" --game-dir "$G" --restore-backup
    ((RC == 0)) && [[ -f $G/$CONFIG_NAME && ! -e $G/$bak ]]; check '--restore-backup restores it' $? "$OUT"
    new_game
    g2=$G
    new_fake_dll "$g2/MirageNet.dll" '000000000000' 'Other.dll'
    printf 'another mod copy' > "$g2/$BC_NAME"
    printf '%s' "$FOREIGN" > "$g2/$CONFIG_NAME"
    run "$UNINSTALL" --game-dir "$g2"
    ((RC == 0)) && [[ -f $g2/MirageNet.dll ]]; check 'a DLL that is not MirageNet is kept' $? "$OUT"
    [[ -f $g2/$CONFIG_NAME ]]; check 'a foreign config is kept' $?
    [[ -f $g2/$BC_NAME ]]; check 'a BouncyCastle DLL that is not the pinned one is kept' $?
    # The pinned file with no MirageNet.dll next to it (removed by hand, or another mod's copy): kept, as install does.
    new_game
    cp -- "$PKG/$BC_NAME" "$G/$BC_NAME"
    run "$UNINSTALL" --game-dir "$G"
    ((RC == 0)) && [[ -f $G/$BC_NAME && $OUT =~ Kept:\ +BouncyCastle.Cryptography.dll ]]; check 'the pinned BouncyCastle DLL without MirageNet.dll is kept' $? "$OUT"
    # Next to a MirageNet.dll that is not MirageNet's: kept too.
    new_game
    new_fake_dll "$G/MirageNet.dll" '000000000000' 'Other.dll'
    cp -- "$PKG/$BC_NAME" "$G/$BC_NAME"
    run "$UNINSTALL" --game-dir "$G"
    ((RC == 0)) && [[ -f $G/$BC_NAME && -f $G/MirageNet.dll ]]; check 'the pinned BouncyCastle DLL next to a foreign MirageNet.dll is kept' $? "$OUT"
}

case_purge() {
    new_game
    run "$INSTALL" --game-dir "$G"
    mkdir -p -- "$G/MirageNet/logs"
    printf '[test]\r\n' > "$G/MirageNet/MirageNet.ini"
    printf 'log\r\n' > "$G/MirageNet/logs/MirageNet.log"
    run "$UNINSTALL" --game-dir "$G"
    [[ -f $G/MirageNet/MirageNet.ini ]]; check 'settings kept' $? "$OUT"
    [[ ! -e $G/MirageNet/install.json ]]; check 'install record removed' $?
    [[ $OUT =~ Kept:\ +MirageNet ]]; check 'summary names the kept folder' $? "$OUT"
    run "$INSTALL" --game-dir "$G"
    run "$UNINSTALL" --game-dir "$G" --purge
    check '--purge succeeds' "$RC" "$OUT"
    [[ ! -e $G/MirageNet ]]; check '--purge removes MirageNet/' $?
    only_exe "$G"; check 'only the exe is left' $? "$(snapshot "$G")"
}

case_purge_links() {
    local outside
    new_game
    run "$INSTALL" --game-dir "$G"
    outside="$WORK/outside-${G##*/}"
    mkdir -- "$outside"
    printf 'outside data' > "$outside/keep.txt"
    ln -s -- "$outside" "$G/MirageNet/research"
    run "$UNINSTALL" --game-dir "$G" --purge
    check '--purge succeeds' "$RC" "$OUT"
    [[ ! -e $G/MirageNet && ! -L $G/MirageNet ]]; check '--purge removes MirageNet/' $?
    [[ -f $outside/keep.txt && $(< "$outside/keep.txt") == 'outside data' ]]; check 'the folder a link inside it points to is untouched' $?
    new_game
    outside="$WORK/outside-${G##*/}"
    mkdir -- "$outside"
    printf 'outside data' > "$outside/keep.txt"
    ln -s -- "$outside" "$G/MirageNet"
    run "$INSTALL" --game-dir "$G"
    check 'install into a linked MirageNet/ succeeds' "$RC" "$OUT"
    run "$UNINSTALL" --game-dir "$G" --purge
    check '--purge of a linked MirageNet/ succeeds' "$RC" "$OUT"
    [[ ! -e $G/MirageNet && ! -L $G/MirageNet ]]; check 'the link is removed' $?
    [[ -f $outside/keep.txt && $(< "$outside/keep.txt") == 'outside data' ]]; check 'the folder it points to is untouched' $?
}

# Starts "sleep 60" under another command name (argv[0]) and waits until /proc shows it; sets FAKE_PID.
start_fake_process() {
    local i
    (exec -a "$1" sleep 60) &
    FAKE_PID=$!
    for ((i = 0; i < 50; i++)); do
        [[ -r /proc/$FAKE_PID/cmdline && $(tr '\0' ' ' < "/proc/$FAKE_PID/cmdline") == "$1"* ]] && break
        sleep 0.1
    done
}
stop_fake_process() { kill "$FAKE_PID" 2> /dev/null; wait "$FAKE_PID" 2> /dev/null; }

case_game_running() {
    new_game
    start_fake_process "/fake/$GAME_EXE_NAME"
    run "$INSTALL" --game-dir "$G"
    ((RC != 0)) && [[ $OUT == *running* ]]; check 'install refused' $? "$OUT"
    run "$UNINSTALL" --game-dir "$G"
    ((RC != 0)) && [[ $OUT == *running* ]]; check 'uninstall refused' $? "$OUT"
    [[ ! -e $G/MirageNet.dll ]]; check 'nothing changed' $?
    stop_fake_process
    start_fake_process "Z:\\GAMES\\${GAME_FOLDER_NAME^^}\\${GAME_EXE_NAME^^}"
    run "$INSTALL" --game-dir "$G"
    ((RC != 0)) && [[ $OUT == *running* ]]; check 'a Windows path in another case counts too' $? "$OUT"
    stop_fake_process
    start_fake_process "notes about $GAME_EXE_NAME and more"
    run "$INSTALL" --game-dir "$G" --what-if
    check 'a command line that only mentions the name does not count' "$RC" "$OUT"
    stop_fake_process
    OUT=$(exec -a "/fake/$GAME_EXE_NAME" "$BASH" -c '"$3" "$1" --game-dir "$2" --what-if; exit $?' _ "$INSTALL" "$G" "$BASH" < /dev/null 2>&1)
    check 'the process that started the script does not count' $? "$OUT"
    run "$INSTALL" --game-dir "$G"
    check 'installs once the game has closed' "$RC" "$OUT"
}

# What install.ps1 writes on Windows PowerShell 5.1 (four-space indents, two spaces after each colon, CRLF).
ps51_record() {
    local dll=$1 cfg=$2 bak=$3
    printf '{\r\n    "format":  1,\r\n    "version":  "0.0.0-test",\r\n    "buildId":  "%s",\r\n' "$BUILD_ID"
    printf '    "installedFrom":  "release package",\r\n    "installedAt":  "2026-01-01T00:00:00Z",\r\n'
    printf '    "gameExe":  {\r\n                    "timeDateStamp":  "0x669E3897",\r\n'
    printf '                    "sizeOfImage":  "0x111BC000",\r\n                    "supported":  true\r\n                },\r\n'
    printf '    "files":  [\r\n                  {\r\n                      "path":  "MirageNet.dll",\r\n'
    printf '                      "sha256":  "%s"\r\n                  },\r\n                  {\r\n' "$dll"
    printf '                      "path":  "%s",\r\n                      "sha256":  "%s"\r\n' "$CONFIG_NAME" "$cfg"
    if [[ -n ${4:-} ]]; then
        printf '                  },\r\n                  {\r\n'
        printf '                      "path":  "%s",\r\n                      "sha256":  "%s"\r\n' "$BC_NAME" "$4"
    fi
    printf '                  }\r\n              ],\r\n    "configBackup":  "%s"\r\n}' "$bak"
}

case_cross_platform() {
    local before bak
    # A record as Windows PowerShell 5.1 writes it (upper-case hashes too) is read by uninstall.sh.
    new_game
    printf '%s' "$FOREIGN" > "$G/$CONFIG_NAME"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    local -a baks=("$G/$CONFIG_NAME".bak-*)
    bak=${baks[0]##*/}
    ps51_record "${DLL_HASH^^}" "$CONFIG_HASH" "$bak" "${BC_HASH^^}" > "$G/MirageNet/install.json"
    read_manifest "$G/MirageNet/install.json"
    [[ $MANIFEST_OK == 1 && $MANIFEST_DLL_SHA == "$DLL_HASH" && ${MANIFEST_BC_SHA:-} == "$BC_HASH" && $MANIFEST_BACKUP == "$bak" && $MANIFEST_BUILD == "$BUILD_ID" ]]
    check 'a PowerShell 5.1 record is read' $? "($MANIFEST_OK, $MANIFEST_DLL_SHA, $MANIFEST_BACKUP)"
    run "$UNINSTALL" --game-dir "$G"
    ((RC == 0)) && [[ $(snapshot "$G") == "$before" ]]; check 'uninstall.sh undoes it' $? "$OUT"
    mkdir -p -- "$G/MirageNet"
    printf '{ "format": 1, "files": [ oops' > "$G/MirageNet/install.json"
    run "$UNINSTALL" --game-dir "$G" --purge
    ((RC == 0)) && [[ $OUT == *'unreadable install record'* ]]; check 'a damaged record is reported and ignored' $? "$OUT"

    if ! command -v pwsh > /dev/null; then
        echo '    (install.ps1 <-> install.sh round trips skipped: pwsh not found)'
        return
    fi
    # install.ps1 then uninstall.sh.
    new_game
    printf '%s' "$FOREIGN" > "$G/$CONFIG_NAME"
    before=$(snapshot "$G")
    OUT=$(pwsh -NoProfile -NonInteractive -File "$PKG/scripts/install.ps1" -GameDir "$G" < /dev/null 2>&1)
    check 'install.ps1 succeeds' $? "$OUT"
    read_manifest "$G/MirageNet/install.json"
    local -a baks2=("$G/$CONFIG_NAME".bak-*)
    [[ $MANIFEST_OK == 1 && $MANIFEST_DLL_SHA == "$DLL_HASH" && $MANIFEST_CONFIG_SHA == "$CONFIG_HASH" && ${MANIFEST_BC_SHA:-} == "$BC_HASH" && $MANIFEST_BACKUP == "${baks2[0]##*/}" ]]
    check 'the record install.ps1 writes is read by the bash side' $? "$(manifest_of "$G")"
    run "$UNINSTALL" --game-dir "$G"
    ((RC == 0)) && [[ $OUT == *'Restored:'* && $(snapshot "$G") == "$before" ]]; check 'uninstall.sh undoes install.ps1' $? "$OUT"
    # install.sh then uninstall.ps1.
    new_game
    printf '%s' "$FOREIGN" > "$G/$CONFIG_NAME"
    before=$(snapshot "$G")
    run "$INSTALL" --game-dir "$G"
    local -a baks3=("$G/$CONFIG_NAME".bak-*)
    OUT=$(MN_FILE="$G/MirageNet/install.json" pwsh -NoProfile -NonInteractive -Command '$m = Get-Content -LiteralPath $env:MN_FILE -Raw | ConvertFrom-Json; "{0}|{1}|{2}|{3}" -f $m.format, (@($m.files) | Where-Object { $_.path -eq "MirageNet.dll" }).sha256, $m.configBackup, $m.gameExe.supported' 2>&1)
    [[ $OUT == "1|$DLL_HASH|${baks3[0]##*/}|True" ]]; check 'the record install.sh writes parses in PowerShell' $? "$OUT"
    OUT=$(pwsh -NoProfile -NonInteractive -File "$PKG/scripts/uninstall.ps1" -GameDir "$G" < /dev/null 2>&1)
    [[ $? == 0 && $OUT == *'Restored:'* && $(snapshot "$G") == "$before" ]]; check 'uninstall.ps1 undoes install.sh' $? "$OUT"
}

# How many yes/no questions a guided run asked.
asked() { echo $(($(count_of "$1" '[Y/n]') + $(count_of "$1" '[y/N]'))); }

# Runs the guided mode with answers on its input (one per line; none = input closed), searching the given Steam root.
guided() {
    local steam=$1
    shift
    local -a feed=(cat /dev/null)
    if (($#)); then feed=(printf '%s\n' "$@"); fi
    OUT=$(MIRAGENET_STEAM_ROOT=$steam "$BASH" -c '. "$1"; STEAM_ROOT_OVERRIDE=$MIRAGENET_STEAM_ROOT; guided_main "$2" "$3"' _ \
        "$PKG/scripts/common.sh" "$PKG/scripts" "$PKG" < <("${feed[@]}") 2>&1)
    RC=$?
}

case_guided() {
    local root="$WORK/guided/Steam" ga gb before installed
    ga="$WORK/guided/LibA/steamapps/common/$GAME_FOLDER_NAME"
    gb="$WORK/guided/LibB/steamapps/common/$GAME_FOLDER_NAME"
    fake_steam "$root" "$WORK/guided/LibA:game" "$WORK/guided/LibB:game"
    before=$(snapshot "$gb")
    guided "$root" 1 2 n
    [[ $OUT == *Install* && $OUT == *Uninstall* && $OUT == *'Check only'* && $OUT == *Quit* ]]; check 'menu shown' $? "$OUT"
    [[ $OUT == *experimental* ]]; check 'says it is experimental' $? "$OUT"
    [[ $OUT == *"$ga"* && $OUT == *"$gb"* ]]; check 'both games listed' $? "$OUT"
    [[ $OUT == *'What if: add MirageNet.dll'* ]]; check 'the plan is shown' $? "$OUT"
    [[ $(count_of "$OUT" '[Y/n]') == 1 ]]; check 'asked yes or no once' $? "$OUT"
    [[ $(snapshot "$gb") == "$before" ]]; check '"n" changes nothing' $?
    guided "$root" 1 2
    [[ $(snapshot "$gb") == "$before" ]]; check 'input closed at the question changes nothing' $? "$OUT"
    guided "$root" 1 2 x
    [[ $(snapshot "$gb") == "$before" ]]; check 'any other answer changes nothing' $? "$OUT"
    guided "$root" '' 2 ''
    [[ -f $gb/MirageNet.dll && ! -e $ga/MirageNet.dll ]]; check 'Enter in the menu and Enter at the question install into the chosen game' $? "$OUT"
    [[ $OUT == *'MirageNet installed into'* ]]; check 'the summary is shown' $? "$OUT"
    installed=$(snapshot "$gb")
    guided "$root" 3 2
    [[ $OUT == *'supported build'* ]]; check 'check only names the exe build' $? "$OUT"
    [[ $OUT == *'MirageNet is installed'* ]]; check 'check only reports the install' $? "$OUT"
    [[ $(asked "$OUT") == 0 ]]; check 'check only asks no yes or no' $? "$OUT"
    [[ $(snapshot "$gb") == "$installed" ]]; check 'check only changes nothing' $?
    guided "$root" 2 2 ''
    [[ $(snapshot "$gb") == "$installed" ]]; check 'Enter does not uninstall' $? "$OUT"
    guided "$root" 2 2 y
    [[ $OUT == *'What if: remove MirageNet.dll'* ]]; check 'uninstall shows its plan' $? "$OUT"
    only_exe "$gb"; check 'uninstall removes it' $? "$OUT"
    guided "$root" q
    ((RC == 0)) && [[ $(count_of "$OUT" 'or type 1, 2, 3 or Q') == 1 && $OUT != *'Game folder'* && $OUT != *'more than one'* ]]; check 'Q quits after one question' $? "$OUT"
    guided "$root"
    ((RC == 0)) && [[ $(count_of "$OUT" 'or type 1, 2, 3 or Q') == 1 ]]; check 'no input (closed terminal) quits' $? "$OUT"
    guided "$root" 7 q
    [[ $(count_of "$OUT" 'or type 1, 2, 3 or Q') == 2 ]]; check 'an unknown choice asks again' $? "$OUT"
    guided "$root" 1 9 q
    [[ $(count_of "$OUT" 'Which one') == 2 && $(asked "$OUT") == 0 ]]; check 'an unknown game number asks again, then quits' $? "$OUT"
}

case_guided_typed_folder() {
    local root="$WORK/guided-none/Steam" g2
    fake_steam "$root"
    new_game
    guided "$root" 1 "$WORK/no-game-here-either" "'$G'" y
    [[ $OUT == *'not found'* ]]; check 'says the game was not found' $? "$OUT"
    [[ $OUT == *'does not hold'* ]]; check 'refuses a folder without the exe' $? "$OUT"
    [[ -f $G/MirageNet.dll ]]; check 'installs into the folder given (quotes removed)' $? "$OUT"
    guided "$root" 1 ''
    ((RC == 0)) && [[ $(asked "$OUT") == 0 ]]; check 'Enter quits' $? "$OUT"
}

case_guided_wrong_build() {
    local root="$WORK/guided-bad/Steam" g before
    fake_steam "$root" "$WORK/guided-bad/LibA:game"
    g="$WORK/guided-bad/LibA/steamapps/common/$GAME_FOLDER_NAME"
    new_fake_exe "$g/$GAME_EXE_NAME" $((GOOD_STAMP + 1)) "$GOOD_SIZE"
    before=$(snapshot "$g")
    guided "$root" 1 y
    [[ $OUT != *'Which one'* ]]; check 'one game: no choice asked' $? "$OUT"
    [[ $OUT == *'not the build MirageNet supports'* ]]; check 'says why' $? "$OUT"
    [[ $(asked "$OUT") == 0 ]]; check 'no yes or no asked' $? "$OUT"
    [[ $(snapshot "$g") == "$before" ]]; check 'nothing changed' $?
}

case_no_prompt() {
    local out
    new_game
    out=$(env -u CI -u GITHUB_ACTIONS -u TF_BUILD MIRAGENET_GAME_DIR="$G" timeout 60 "$BASH" "$INSTALL" < /dev/null 2>&1)
    check 'no arguments, input closed: finishes' $? "$out"
    [[ $out != *'Check only'* && -f $G/MirageNet.dll ]]; check 'no menu; installs as before (MIRAGENET_GAME_DIR)' $? "$out"
    out=$(printf '2\ny\n' | env -u CI -u GITHUB_ACTIONS -u TF_BUILD MIRAGENET_GAME_DIR="$G" timeout 60 "$BASH" "$UNINSTALL" 2>&1)
    [[ $out != *'Check only'* ]] && only_exe "$G"; check 'no arguments, input piped: no menu, answers ignored' $? "$out"
    if script --version 2> /dev/null | grep -q util-linux; then
        out=$(printf 'q\n' | env -u CI -u GITHUB_ACTIONS -u TF_BUILD MIRAGENET_STEAM_ROOT="$WORK/no-steam" timeout 60 \
            script -qec "\"$BASH\" \"$INSTALL\"" /dev/null 2>&1)
        [[ $out == *'or type 1, 2, 3 or Q'* ]]; check 'a terminal gets the menu' $? "$out"
        out=$(printf 'q\n' | env CI=true MIRAGENET_GAME_DIR="$G" timeout 60 script -qec "\"$BASH\" \"$INSTALL\" --what-if" /dev/null 2>&1)
        [[ $out != *'or type 1'* && $out == *'What if:'* ]]; check 'a terminal with an argument gets no menu' $? "$out"
    else
        echo '    (terminal check skipped: util-linux script not found)'
    fi
}

run_case 'the scripts check the same exe build as src/Game/Addresses.cs' case_build_constants
run_case 'only backup names the installer makes are accepted from an install record' case_backup_names
run_case 'Steam library folders are read from libraryfolders.vdf' case_vdf
run_case 'the game is found in every library of the native and Flatpak Steam roots' case_discovery
run_case 'install from a release package, and its install record' case_install_record
run_case 'reinstall over itself, then uninstall' case_reinstall
run_case 'an existing foreign config is backed up, then restored by uninstall' case_foreign_config
run_case 'uninstall ignores a backup name in the record that points outside the game folder' case_outside_backup
run_case 'a backup with the "-2" suffix is restored' case_collision_backup
run_case 'a reinstall after the MirageNet folder was removed records the earlier backup again' case_lost_record
run_case '--what-if changes nothing' case_what_if
run_case 'a wrong exe build is refused; --force installs anyway' case_wrong_build
run_case 'uninstall keeps a MirageNet.dll that does not match the record' case_changed_dll
run_case 'uninstall keeps a BouncyCastle DLL that does not match the record' case_changed_bc
run_case 'a release package without the pinned BouncyCastle DLL is refused before any change' case_package_without_bc
run_case 'an existing BouncyCastle DLL: a different one stops the install; the pinned one is kept and left by uninstall' case_existing_bc
run_case 'a hand install or a recorded older pin: the BouncyCastle DLL is MirageNet'"'"'s own and is replaced' case_hand_install_bc
run_case 'a BouncyCastle DLL that is not provably MirageNet'"'"'s stops the install, even next to MirageNet.dll' case_foreign_bc_with_mirage
run_case 'uninstall without an install record (manual install)' case_no_record
run_case 'settings and logs are kept unless --purge' case_purge
run_case '--purge removes a link in MirageNet/ (or MirageNet/ itself as a link), never what it points to' case_purge_links
run_case 'install and uninstall refuse while the game runs' case_game_running
run_case 'install records are shared with the PowerShell scripts' case_cross_platform
run_case 'guided mode: menu, game choice, plan, then yes or no' case_guided
run_case 'guided mode: no game found asks for the folder' case_guided_typed_folder
run_case 'guided mode: an unsupported build stops before the question' case_guided_wrong_build
run_case 'no arguments without a terminal: no menu and no prompt' case_no_prompt

if ((KEEP)); then echo "Work folder kept: $WORK"; else rm -rf -- "$WORK"; fi
echo
if ((FAILED == 0)); then echo "test-install.sh: all checks passed ($PASSED)"; exit 0; fi
echo "test-install.sh: $FAILED check(s) FAILED, $PASSED passed"
exit 1
