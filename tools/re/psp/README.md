# PSP (Birth by Sleep Final Mix, ULJM-05775) analysis tools

Used to study the original ad-hoc multiplayer code in **your own** PSP dump. Nothing from the game is stored here;
everything is regenerated from the ROM.

1. Convert a CHD dump to ISO with MAME's `chdman extractdvd -i game.chd -o game.iso`.
2. `python iso9660.py game.iso` lists files; `python iso9660.py game.iso out SYSDIR/EBOOT.BIN .ELF PARAM.SFO` extracts.
   Some fan-translation patches ship `EBOOT.BIN` already decrypted. Retail EBOOTs (`~PSP` header) must be
   decrypted first (PPSSPP's "dump decrypted EBOOT" developer option).
   Every path it extracts stays inside the output folder: a record name that is empty, `.` or `..`, or holds `/`,
   `\` or `:`, and a directory that points back at one being read, stop it with an error. So do directories nested
   more than 64 deep, more than 1,000,000 directory records in one walk, and a truncated record; a damaged image or a
   file it can't write ends in one `iso9660: ...` error line. Its test uses synthetic images only:
   `python tools/re/psp/test_iso9660.py` from the repository root.
3. `python psp_nidnames.py out/PSP_GAME/SYSDIR/EBOOT.BIN <ppsspp>/Core/HLE` names the imported system functions.
4. `python pspdis.py out/PSP_GAME/SYSDIR/EBOOT.BIN eboot` writes `eboot.asm` + `eboot_xrefs.pkl` (capstone);
   `pspfuncs.py` gives function boundaries / callers / per-function disassembly on top of that.
5. Decompiling: Ghidra 12.2 (Java 25) + the `ghidra-allegrex` extension v21.6. Import the EBOOT headless and run
   `ghidra_scripts/ApplyNames.java <names.txt>` then `ghidra_scripts/DecompileList.java <addrs.txt> <out.c>`.
   In sandboxed environments, set `application.settingsdir`, `application.cachedir`, `application.tempdir` and
   `java.io.tmpdir` in Ghidra's `support/launch.properties` to a normal folder (the OSGi script host fails otherwise).
