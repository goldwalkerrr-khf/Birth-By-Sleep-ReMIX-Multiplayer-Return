# Reverse-engineering scripts

Static-analysis helpers used to find every address in `src/Game/Addresses.cs`. They read the game executable
directly (never the running game) and need Python 3 with `capstone` and `pefile`:

    python -m venv .venv && .venv\Scripts\python -m pip install capstone pefile

Run them from this folder (set `BBS_EXE` if the game lives elsewhere). Typical order:

| Script | Purpose |
|---|---|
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
