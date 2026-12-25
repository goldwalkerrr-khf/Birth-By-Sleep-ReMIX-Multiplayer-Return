#!/usr/bin/env bash
# Removes MirageNet from the game folder on Linux or a Steam Deck, using the install record (MirageNet/install.json)
# that install.sh or install.cmd writes. EXPERIMENTAL: the Linux counterpart of uninstall.cmd, with the same rules.
#   bash scripts/uninstall.sh                     in a terminal, no arguments: the guided mode (a menu, the game found
#                                                 through Steam, the plan, then y/N)
#   bash scripts/uninstall.sh --game-dir <dir>    no questions: remove MirageNet's three files, put back a config backed
#                                                 up at install time, and keep MirageNet/ (settings, logs, dumps)
#   bash scripts/uninstall.sh --purge             also remove MirageNet/
#   bash scripts/uninstall.sh --what-if           list every change without making any
#   bash scripts/uninstall.sh --restore-backup    without an install record (a manual install): also restore the newest
#                                                 "...exe.config.bak-*" backup
#   bash scripts/uninstall.sh --steam-root <dir>  look for the game in that Steam folder only (MIRAGENET_STEAM_ROOT too)
# Only files that are identifiably MirageNet's are removed; anything else is kept, and the summary says so.
set -euo pipefail
export LC_ALL=C

SCRIPT_DIR=$(cd -P -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
ROOT=$(cd -P -- "$SCRIPT_DIR/.." && pwd -P)   # the release package or repository root; this script lives in scripts/
# shellcheck source=scripts/common.sh
. "$SCRIPT_DIR/common.sh"

ARGC=$#
GAME_DIR_ARG=''
PURGE=0
RESTORE_BACKUP=0
WHAT_IF=0
STEAM_ROOT_OVERRIDE=${MIRAGENET_STEAM_ROOT:-}
while (($#)); do
    case $1 in
        --game-dir) (($# >= 2)) || die '--game-dir needs a folder.'; GAME_DIR_ARG=$2; shift 2 ;;
        --game-dir=*) GAME_DIR_ARG=${1#*=}; shift ;;
        --steam-root) (($# >= 2)) || die '--steam-root needs a folder.'; STEAM_ROOT_OVERRIDE=$2; shift 2 ;;
        --steam-root=*) STEAM_ROOT_OVERRIDE=${1#*=}; shift ;;
        --purge) PURGE=1; shift ;;
        --restore-backup) RESTORE_BACKUP=1; shift ;;
        --what-if) WHAT_IF=1; shift ;;
        -h | --help) print_header "${BASH_SOURCE[0]}"; exit 0 ;;
        *) die "Unknown option: $1 (see --help). Nothing was changed." ;;
    esac
done

# No arguments in a terminal where someone can answer: the guided mode (see install.sh). Otherwise no questions.
if use_guided "$ARGC"; then guided_main "$SCRIPT_DIR" "$ROOT" 2; exit 0; fi

find_game_dir "$GAME_DIR_ARG" "$ROOT"
if game_running; then die 'Birth by Sleep is running. Close the game before uninstalling.'; fi

REMOVED=()
RESTORED=()
KEPT=()
act() { if ((WHAT_IF)); then echo "What if: $1"; fi; }

DLL="$GAME_DIR/MirageNet.dll"
BC_DLL="$GAME_DIR/$BC_DLL_NAME"
CONFIG="$GAME_DIR/$CONFIG_NAME"
DATA_DIR="$GAME_DIR/MirageNet"
MANIFEST="$DATA_DIR/install.json"
read_manifest "$MANIFEST"
if ((!MANIFEST_OK)); then echo "No install record (MirageNet/install.json) found; only files that are clearly MirageNet's are removed."; fi

# MirageNet.dll: the one recorded at install (same SHA-256), or, without a record, a DLL whose version information
# names it MirageNet.dll.
DLL_IS_MINE=0
if [[ -e $DLL ]]; then
    mine=0
    why=''
    if ((MANIFEST_OK)); then
        if [[ -n $MANIFEST_DLL_SHA && $MANIFEST_DLL_SHA == "$(sha256_of "$DLL")" ]]; then mine=1
        else why='it is not the MirageNet.dll recorded at install (different SHA-256)'; fi
    else
        name=$(version_string "$DLL" OriginalFilename 2> /dev/null) || name=''
        if [[ $name == MirageNet.dll ]]; then mine=1; else why='it is not a MirageNet assembly'; fi
    fi
    DLL_IS_MINE=$mine
    if ((mine)); then
        act 'remove MirageNet.dll'
        if ((!WHAT_IF)); then rm -f -- "$DLL"; fi
        REMOVED+=('MirageNet.dll')
    else
        warn "Keeping MirageNet.dll: $why. Delete it by hand if you are sure it is not needed."
        KEPT+=("MirageNet.dll ($why)")
    fi
fi

# BouncyCastle.Cryptography.dll: the one recorded at install (same SHA-256), or, without any record (a manual
# install), the exact file MirageNet ships (the pinned SHA-256) next to a MirageNet.dll found above. A record without
# an entry for it comes from a version that did not install it, and an entry marked preExisting means the file was
# there before MirageNet: both stay. So does the pinned file without MirageNet next to it, as install treats it: it
# may be another mod's copy.
if [[ -e $BC_DLL ]]; then
    mine=0
    why=''
    have=$(sha256_of "$BC_DLL")
    if ((MANIFEST_OK)); then
        if ((MANIFEST_BC_PRE)); then why='it was there before MirageNet was installed'
        elif [[ -n $MANIFEST_BC_SHA && $MANIFEST_BC_SHA == "$have" ]]; then mine=1
        elif [[ -n $MANIFEST_BC_SHA ]]; then why="it is not the $BC_DLL_NAME recorded at install (different SHA-256)"
        else why='the install record does not list it'; fi
    else
        if [[ $have != "$BOUNCYCASTLE_SHA256" ]]; then why="it is not the $BC_DLL_NAME MirageNet ships (different SHA-256)"
        elif ((!DLL_IS_MINE)); then why="there is no install record and no MirageNet assembly next to it, so it may be another mod's"
        else mine=1; fi
    fi
    if ((mine)); then
        act "remove $BC_DLL_NAME"
        if ((!WHAT_IF)); then rm -f -- "$BC_DLL"; fi
        REMOVED+=("$BC_DLL_NAME")
    else
        warn "Keeping $BC_DLL_NAME: $why. Delete it by hand if you are sure it is not needed."
        KEPT+=("$BC_DLL_NAME ($why)")
    fi
fi

# The config: removed only if it is MirageNet's loader config.
CONFIG_IS_MINE=0
if is_mirage_config "$CONFIG"; then CONFIG_IS_MINE=1; fi
if ((CONFIG_IS_MINE)); then
    act "remove $CONFIG_NAME"
    if ((!WHAT_IF)); then rm -f -- "$CONFIG"; fi
    REMOVED+=("$CONFIG_NAME")
elif [[ -e $CONFIG ]]; then
    KEPT+=("$CONFIG_NAME (not MirageNet's)")
fi

# A config backed up at install time goes back in place.
BACKUP=''
if ((MANIFEST_OK)); then
    if [[ -n $MANIFEST_BACKUP ]] && ! valid_backup_name "$MANIFEST_BACKUP"; then
        warn "Ignoring the config backup named in the install record ($MANIFEST_BACKUP): not a backup name the installer makes."
    elif [[ -n $MANIFEST_BACKUP ]]; then
        if [[ -f $GAME_DIR/$MANIFEST_BACKUP ]]; then BACKUP=$MANIFEST_BACKUP
        else warn "The config backup recorded at install ($MANIFEST_BACKUP) is missing; nothing to restore."; fi
    fi
else
    newest=''
    for f in "$GAME_DIR/$CONFIG_NAME".bak-*; do
        if [[ -f $f ]]; then newest=${f##*/}; fi   # glob order is name order, so the last one is the newest
    done
    if [[ -n $newest ]] && ((RESTORE_BACKUP)); then
        BACKUP=$newest
    elif [[ -n $newest ]]; then
        echo "Found the config backup $newest. Without an install record it is not restored automatically; run uninstall.sh --restore-backup to restore it."
        KEPT+=("$newest (backup, not restored; use --restore-backup)")
    fi
fi
if [[ -n $BACKUP ]]; then
    if [[ -e $CONFIG ]] && ((!CONFIG_IS_MINE)); then
        warn "Not restoring $BACKUP because $CONFIG_NAME exists and is not MirageNet's."
        KEPT+=("$BACKUP (backup, not restored because $CONFIG_NAME exists)")
    else
        act "restore $CONFIG_NAME from $BACKUP"
        if ((!WHAT_IF)); then mv -f -- "$GAME_DIR/$BACKUP" "$CONFIG"; fi
        RESTORED+=("$CONFIG_NAME (from $BACKUP)")
    fi
fi
# With a record, a backup the installer made that the record doesn't name (left by an install whose record was lost)
# is not restored, only listed, so the summary never says the folder is as before while one is left. Once the record
# is gone, --restore-backup restores the newest one, so only that one gets the hint, and only when this run removes
# the record (not under --what-if) and nothing was restored into a free config place.
if ((MANIFEST_OK)); then
    newest=''
    if ((!WHAT_IF && ${#RESTORED[@]} == 0)) && { ((CONFIG_IS_MINE)) || [[ ! -e $CONFIG ]]; }; then
        for f in "$GAME_DIR/$CONFIG_NAME".bak-*; do
            if [[ -f $f ]]; then newest=${f##*/}; fi   # the one --restore-backup picks: the last in name order
        done
    fi
    for f in "$GAME_DIR/$CONFIG_NAME".bak-*; do
        name=${f##*/}
        if [[ -f $f ]] && valid_backup_name "$name" && [[ $name != "$BACKUP" ]]; then
            hint=''
            if [[ $name == "$newest" ]]; then hint='; run uninstall.sh --restore-backup to restore it'; fi
            KEPT+=("$name (backup the install record doesn't name, not restored$hint)")
        fi
    done
fi

# MirageNet/: the install record goes; settings, logs and research dumps stay unless --purge.
if [[ -d $DATA_DIR ]]; then
    if ((PURGE)); then
        act 'remove the folder MirageNet/ and everything in it'
        if ((!WHAT_IF)); then
            if [[ -L $DATA_DIR ]]; then rm -f -- "$DATA_DIR"; else rm -rf -- "$GAME_DIR/MirageNet"; fi
        fi
        REMOVED+=('MirageNet/ (settings, logs, research dumps, install record)')
    else
        if [[ -e $MANIFEST ]]; then
            act 'remove the install record MirageNet/install.json'
            if ((!WHAT_IF)); then rm -f -- "$MANIFEST"; fi
            REMOVED+=('MirageNet/install.json (install record)')
        fi
        left=0
        for f in "$DATA_DIR"/* "$DATA_DIR"/.[!.]* "$DATA_DIR"/..?*; do
            if [[ -e $f || -L $f ]] && [[ ${f##*/} != install.json ]]; then left=1; break; fi
        done
        if ((left == 0)); then
            act 'remove the empty folder MirageNet/'
            if ((!WHAT_IF)); then rmdir -- "$DATA_DIR"; fi
            REMOVED+=('MirageNet/ (empty)')
        else
            KEPT+=('MirageNet/ (settings, logs, research dumps; --purge removes it)')
        fi
    fi
fi

echo
if ((WHAT_IF)); then echo "Dry run (--what-if): nothing was changed in $GAME_DIR."
elif ((${#REMOVED[@]} == 0 && ${#RESTORED[@]} == 0)); then echo "MirageNet was not found in $GAME_DIR; nothing was removed."
else echo "MirageNet uninstalled from $GAME_DIR"; fi
labels=('Removed:  ' 'Restored: ' 'Kept:     ')
if ((WHAT_IF)); then labels=('Would remove:  ' 'Would restore: ' 'Would keep:    '); fi
for x in ${REMOVED[@]+"${REMOVED[@]}"}; do echo "  ${labels[0]}$x"; done
for x in ${RESTORED[@]+"${RESTORED[@]}"}; do echo "  ${labels[1]}$x"; done
for x in ${KEPT[@]+"${KEPT[@]}"}; do echo "  ${labels[2]}$x"; done
if ((!WHAT_IF && MANIFEST_OK && ${#KEPT[@]} == 0)); then
    echo 'The game folder is as it was before MirageNet was installed.'
fi
