## What this changes

<!-- A short description, and the issue it closes if any ("Closes #12"). -->

## Behaviour changes

<!-- Anything players notice: protocol version bump (everyone must update), settings, logs, install steps. "None" is fine. -->

## Checklist

- [ ] `build.cmd -Test` passes (the `build` workflow runs it too).
- [ ] `tools\check-repo.ps1` passes, with my own identifiers in `.private-strings.txt`.
- [ ] Nothing from the game: no game files, extracted data, disassembly or decompiled code (Rule 1).
- [ ] Nothing personal: no names, Steam IDs, logs, settings or crash dumps (Rule 2).
- [ ] New behaviour that can be tested without the game has a test in `tests/`.
- [ ] If the network protocol changed, `Session.ProtocolVersion` is bumped and noted above.
- [ ] Docs updated where needed (README, docs/RE-NOTES.md, docs/ROADMAP.md).
