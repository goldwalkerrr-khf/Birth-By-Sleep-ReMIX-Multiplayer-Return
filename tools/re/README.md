# Reverse-engineering scripts

Static-analysis helpers used to find every address in `src/Game/Addresses.cs`. They read the game executable
directly (never the running game) and need Python 3 with `capstone` and `pefile`:

    python -m venv .venv && .venv\Scripts\python -m pip install capstone pefile

`check-game.py` is the exception: it needs only Python 3's standard library, runs from any folder and is the first
step after a game update (see [docs/GAME-UPDATES.md](../../docs/GAME-UPDATES.md)). It reads the exe's PE header and
compares it with the supported build in `src/Game/Addresses.cs`; `--deep` also compares the code bytes MirageNet
checks. Its tests use synthetic PE files only: `python tools/re/test_check_game.py` from the repository root.

Run the others from this folder (set `BBS_EXE` if the game lives elsewhere). Typical order:

| Script | Purpose |
|---|---|
| `check-game.py <game folder or exe> [--deep] [--json]` | Is this the supported build? Exit 0 yes, 2 a different build, 1 not the game exe or an error |
| `pe_imports.py <exe>` | PE sections and imported functions |
| `clrhdr.py` | Confirms the exe is a mixed native/.NET (C++/CLI) image |
| `strs.py <exe> out.txt` | All ASCII/UTF-16 strings with file offsets |
| `build_xrefs.py` | Disassembles `.text` once; writes `xrefs.pkl` (call / RIP-relative references) |
| `rtti.py` | Recovers class names + vtables from MSVC RTTI; writes `vtables.pkl` |
| `hier.py <regex>` | Class inheritance from RTTI |
| `vtdump.py <rtti names...>` | Virtual functions of classes, with sizes |
| `handlers.py <names...>` | Script-command name -> native handler (the game's script VM tables) |
| `d.py <va...>` | Disassemble whole functions |
| `xr.py <va...>` / `fstart.py <va...>` | Who references an address / which function contains it and its callers |
| `iat.py <imports...>` | Import-address-table slots and their call sites |
| `fulldis.py` | Full linear disassembly to `full.asm` (grep-friendly) |
| `region.py <lo> <hi>` | Function list for an address range with strings used |
| `findptr.py`, `dataptr.py` | Data-table pointers to strings / functions |
| `exports.py <dll> <regex>` | DLL exports (used on steam_api64.dll) |
