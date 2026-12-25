#!/usr/bin/env bash
# Installs MirageNet into the KINGDOM HEARTS HD 1.5+2.5 ReMIX folder on Linux or a Steam Deck (the game runs through
# Proton). EXPERIMENTAL: the Linux counterpart of install.cmd, with the same checks and the same install record.
# Adds three files next to the game exe, plus a MirageNet folder for settings, logs and the install record:
#   MirageNet.dll
#   BouncyCastle.Cryptography.dll   (the encryption library, MIT; checked against its pinned SHA-256)
#   KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config
#   MirageNet/install.json   (what was installed, with SHA-256 hashes, and any config backup)
# A config that belongs to something else is backed up first; uninstall.sh (or uninstall.cmd) restores it.
#   bash scripts/install.sh                     in a terminal, no arguments: the guided mode (a menu, the game found
#                                               through Steam, the plan, then Enter to install)
#   bash scripts/install.sh --game-dir <dir>    install into that game folder, no questions
#   bash scripts/install.sh --what-if           list every change without making any
#   bash scripts/install.sh --force             install even if the exe isn't the supported Steam build
#   bash scripts/install.sh --steam-root <dir>  look for the game in that Steam folder only (MIRAGENET_STEAM_ROOT too)
# It never builds: it installs the files of an unzipped release ZIP (the three files next to the scripts folder), or a
# repository checkout's already built bin/ (MirageNet.dll and BouncyCastle.Cryptography.dll).
set -euo pipefail
export LC_ALL=C

SCRIPT_DIR=$(cd -P -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
ROOT=$(cd -P -- "$SCRIPT_DIR/.." && pwd -P)   # the release package or repository root; this script lives in scripts/
# shellcheck source=scripts/common.sh
. "$SCRIPT_DIR/common.sh"

usage() {
    print_header "${BASH_SOURCE[0]}"
    echo
    echo "$EXPERIMENTAL_NOTE"
}

ARGC=$#
GAME_DIR_ARG=''
FORCE=0
WHAT_IF=0
STEAM_ROOT_OVERRIDE=${MIRAGENET_STEAM_ROOT:-}
while (($#)); do
    case $1 in
        --game-dir) (($# >= 2)) || die '--game-dir needs a folder.'; GAME_DIR_ARG=$2; shift 2 ;;
        --game-dir=*) GAME_DIR_ARG=${1#*=}; shift ;;
        --steam-root) (($# >= 2)) || die '--steam-root needs a folder.'; STEAM_ROOT_OVERRIDE=$2; shift 2 ;;
        --steam-root=*) STEAM_ROOT_OVERRIDE=${1#*=}; shift ;;
        --force) FORCE=1; shift ;;
        --what-if) WHAT_IF=1; shift ;;
        -h | --help) usage; exit 0 ;;
        *) die "Unknown option: $1 (see --help). Nothing was changed." ;;
    esac
done

# No arguments in a terminal where someone can answer: the guided mode, which runs this script again with --game-dir.
# Any argument, CI or redirected input or output: no questions.
if use_guided "$ARGC"; then guided_main "$SCRIPT_DIR" "$ROOT" 1; exit 0; fi

# Where the files come from: a release package, or a checkout's bin/ (never built here).
VERSION=''
if [[ -f $ROOT/MirageNet.dll && -f $ROOT/$CONFIG_NAME ]]; then
    FROM='release package'
    DLL_SRC="$ROOT/MirageNet.dll"
    BC_SRC="$ROOT/$BC_DLL_NAME"
    CONFIG_SRC="$ROOT/$CONFIG_NAME"
    if [[ -f $ROOT/VERSION.txt ]]; then
        IFS= read -r VERSION < "$ROOT/VERSION.txt" || true
        VERSION=${VERSION%$'\r'}
        VERSION=${VERSION//[[:space:]]/}
    fi
elif [[ -f $ROOT/bin/MirageNet.dll && -f $ROOT/loader/$CONFIG_NAME ]]; then
    FROM='sources'
    DLL_SRC="$ROOT/bin/MirageNet.dll"
    BC_SRC="$ROOT/bin/$BC_DLL_NAME"
    CONFIG_SRC="$ROOT/loader/$CONFIG_NAME"
    mod=''
    if [[ -f $ROOT/src/Mod.cs ]]; then mod=$(< "$ROOT/src/Mod.cs"); fi
    if [[ $mod =~ const\ string\ Version\ =\ \"([^\"]+)\" ]]; then VERSION=${BASH_REMATCH[1]}; fi
    echo 'Using the already built bin/MirageNet.dll (install.sh never builds; rebuild after updating the sources).'
else
    die "Found neither a release package (MirageNet.dll and $CONFIG_NAME next to the scripts folder) nor a built bin/MirageNet.dll in $ROOT. install.sh never builds: download a release ZIP and unzip it."
fi
# The encryption library must be the pinned file; checked before anything in the game folder is touched.
[[ -f $BC_SRC ]] || die "$BC_DLL_NAME is missing next to MirageNet.dll ($BC_SRC). Unzip the whole release ZIP (or run scripts/build.ps1 for a checkout). Nothing was changed."
bc_have=$(sha256_of "$BC_SRC")
[[ $bc_have == "$BOUNCYCASTLE_SHA256" ]] || die "$BC_SRC is not the pinned $BC_DLL_NAME (SHA-256 $bc_have, expected $BOUNCYCASTLE_SHA256). Nothing was changed."

# The game folder and its exe.
find_game_dir "$GAME_DIR_ARG" "$ROOT"
EXE_OK=0
found='not a readable Windows executable'
if read_exe_build "$GAME_DIR/$GAME_EXE_NAME"; then EXE_OK=1; found=$EXE_TEXT; fi
if ((EXE_OK == 0 || EXE_SUPPORTED == 0)); then
    msg="This Birth by Sleep exe ($found) is not the build MirageNet supports: $SUPPORTED_BUILD_TEXT. Other releases, such as the Epic Games Store version, are not supported."
    ((FORCE)) || die "$msg Nothing was changed. Run with --force to install anyway (MirageNet then stays passive in the game)."
    warn "$msg Installing anyway (--force); MirageNet will stay passive in the game."
fi
if game_running; then die 'Birth by Sleep is running. Close the game before installing.'; fi

CHANGES=()
step() {
    CHANGES+=("$1")
    if ((WHAT_IF)); then echo "What if: $1"; fi
}

CONFIG="$GAME_DIR/$CONFIG_NAME"
DATA_DIR="$GAME_DIR/MirageNet"
MANIFEST="$DATA_DIR/install.json"

# A config backup recorded by an earlier install stays recorded, so a reinstall doesn't lose track of it.
BACKUP=''
read_manifest "$MANIFEST"

# An existing BouncyCastle.Cryptography.dll is MirageNet's own, and replaced like MirageNet.dll (so a release with a
# new pin updates it), only when the file itself shows it: the install record lists it as MirageNet's (not
# pre-existing) with the same SHA-256, or MirageNet was here before (a record or MirageNet.dll) and the file is one of
# MirageNet's published pins (a hand install). A file recorded as pre-existing, or the exact current pin with no
# MirageNet here, belongs to someone else (another mod) and is kept as it is and recorded as pre-existing, so
# uninstall leaves it. Any other file stops the install before anything is changed: it is never overwritten or moved.
# Same rule as install.ps1.
BC_TARGET="$GAME_DIR/$BC_DLL_NAME"
BC_PRE=0
if [[ -e $BC_TARGET ]]; then
    bc_there=$(sha256_of "$BC_TARGET")
    bc_mirage_here=0
    if ((MANIFEST_OK)) || [[ -e $GAME_DIR/MirageNet.dll ]]; then bc_mirage_here=1; fi
    if ((MANIFEST_OK)) && ((MANIFEST_BC_PRE)); then
        [[ $bc_there == "$BOUNCYCASTLE_SHA256" ]] || die "$BC_TARGET belongs to another mod (it was there before MirageNet) and has changed (SHA-256 $bc_there, expected $BOUNCYCASTLE_SHA256). Nothing was changed; move it away (or remove that mod) and install again."
        BC_PRE=1
    elif ((MANIFEST_OK)) && [[ -n $MANIFEST_BC_SHA && $bc_there == "$MANIFEST_BC_SHA" ]]; then
        : # MirageNet's own, as recorded
    elif ((bc_mirage_here)) && is_published_bc_pin "$bc_there"; then
        : # MirageNet's own, installed by hand or recorded before the record listed it
    elif ((!bc_mirage_here)) && [[ $bc_there == "$BOUNCYCASTLE_SHA256" ]]; then
        BC_PRE=1
    else
        die "$BC_TARGET is already there and is not one MirageNet installed (SHA-256 $bc_there; this MirageNet needs $BOUNCYCASTLE_SHA256). It may belong to another mod. Nothing was changed; move it away (or remove that mod) and install again."
    fi
fi
if ((MANIFEST_OK)) && valid_backup_name "$MANIFEST_BACKUP" && [[ -e $GAME_DIR/$MANIFEST_BACKUP ]]; then BACKUP=$MANIFEST_BACKUP; fi
CONFIG_IS_MINE=0
if is_mirage_config "$CONFIG"; then CONFIG_IS_MINE=1; fi
# No install record (the MirageNet folder was removed) but MirageNet's config in place: the config it replaced is the
# newest backup an earlier install made, so that one is recorded again and uninstall still puts it back.
if ((!MANIFEST_OK && CONFIG_IS_MINE)); then
    earlier=''
    for f in "$GAME_DIR/$CONFIG_NAME".bak-*; do
        if [[ -f $f ]] && valid_backup_name "${f##*/}"; then earlier=${f##*/}; fi   # glob order is name order
    done
    if [[ -n $earlier ]]; then
        BACKUP=$earlier
        step "record the config backup $BACKUP from an earlier install again (the install record was gone)"
    fi
fi
if [[ -f $CONFIG ]] && ((!CONFIG_IS_MINE)); then
    if [[ -n $BACKUP ]]; then warn "An earlier config backup stays on disk but is no longer recorded: $BACKUP"; fi
    stamp=$(date +%Y%m%d-%H%M%S)
    BACKUP="$CONFIG_NAME.bak-$stamp"
    i=2
    while [[ -e $GAME_DIR/$BACKUP ]]; do BACKUP="$CONFIG_NAME.bak-$stamp-$i"; i=$((i + 1)); done
    step "back up the existing config (not MirageNet's) to $BACKUP"
    if ((!WHAT_IF)); then copy_safely "$CONFIG" "$GAME_DIR/$BACKUP"; fi
fi

if [[ ! -d $DATA_DIR ]]; then
    step 'create the folder MirageNet/ (settings, logs, install record)'
    if ((!WHAT_IF)); then mkdir -- "$DATA_DIR"; fi
fi
for pair in "$DLL_SRC|MirageNet.dll" "$BC_SRC|$BC_DLL_NAME" "$CONFIG_SRC|$CONFIG_NAME"; do
    src=${pair%|*}
    name=${pair##*|}
    if ((BC_PRE)) && [[ $name == "$BC_DLL_NAME" ]]; then
        step "keep the existing $BC_DLL_NAME (the pinned file, there before MirageNet; uninstall leaves it)"
        continue
    fi
    verb=add
    if [[ -e $GAME_DIR/$name ]]; then verb=replace; fi
    step "$verb $name"
    if ((!WHAT_IF)); then copy_safely "$src" "$GAME_DIR/$name"; fi
done
step 'write the install record MirageNet/install.json'

if ((WHAT_IF)); then
    echo
    echo "Dry run (--what-if): nothing was changed in $GAME_DIR."
    exit 0
fi

# The install record, in the same format install.ps1 writes (see Read-InstallManifest and uninstall.ps1).
BUILD_ID=$(version_string "$GAME_DIR/MirageNet.dll" ProductVersion) || BUILD_ID=''
if ((EXE_OK)); then
    supported=false
    if ((EXE_SUPPORTED)); then supported=true; fi
    printf -v exe_json '{\n    "timeDateStamp": "0x%08X",\n    "sizeOfImage": "0x%08X",\n    "supported": %s\n  }' \
        "$EXE_STAMP" "$EXE_SIZE" "$supported"
else
    exe_json=null
fi
tmp="$MANIFEST.miragenet-tmp"
{
    printf '{\n'
    printf '  "format": 1,\n'
    printf '  "version": %s,\n' "$(json_str "$VERSION")"
    printf '  "buildId": %s,\n' "$(json_str "$BUILD_ID")"
    printf '  "installedFrom": %s,\n' "$(json_str "$FROM")"
    printf '  "installedAt": "%s",\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
    printf '  "gameExe": %s,\n' "$exe_json"
    printf '  "files": [\n'
    printf '    {\n      "path": "MirageNet.dll",\n      "sha256": "%s"\n    },\n' "$(sha256_of "$GAME_DIR/MirageNet.dll")"
    if ((BC_PRE)); then
        printf '    {\n      "path": "%s",\n      "sha256": "%s",\n      "preExisting": true\n    },\n' "$BC_DLL_NAME" "$(sha256_of "$BC_TARGET")"
    else
        printf '    {\n      "path": "%s",\n      "sha256": "%s"\n    },\n' "$BC_DLL_NAME" "$(sha256_of "$BC_TARGET")"
    fi
    printf '    {\n      "path": %s,\n      "sha256": "%s"\n    }\n' "$(json_str "$CONFIG_NAME")" "$(sha256_of "$CONFIG")"
    printf '  ],\n'
    printf '  "configBackup": %s\n' "$(json_str "$BACKUP")"
    printf '}\n'
} > "$tmp"
mv -f -- "$tmp" "$MANIFEST"

echo
echo "MirageNet installed into $GAME_DIR"
for c in "${CHANGES[@]}"; do echo "  - $c"; done
if [[ -n $BACKUP ]]; then echo "The previous config is kept as $BACKUP; uninstall.sh puts it back. If another mod needs it, its settings must be merged by hand."; fi
echo 'Start Birth by Sleep from Steam as usual. To play together, go to the Mirage Arena, use the terminal and choose'
echo 'Mirage Link: one player hosts, the others join. (Ctrl+F12 shows the same as a window.)'
echo "Logs:     $GAME_DIR/MirageNet/logs/MirageNet.log"
echo "Settings: $GAME_DIR/MirageNet/MirageNet.ini (created on first start)"
echo 'To remove MirageNet, run: bash scripts/uninstall.sh'
echo "$EXPERIMENTAL_NOTE"
