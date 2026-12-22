# Releasing MirageNet

A release is a `vX.Y.Z` tag on `main`. The `release` workflow (`.github/workflows/release.yml`) builds and tests the
tag, packs `MirageNet-vX.Y.Z.zip` and creates a **draft** release. Nothing is published automatically: a maintainer
reviews the draft and publishes it by hand.

`CHANGELOG.md` is the single source of release notes. Each release starts with its version's section from that file,
followed by the ZIP's build id and SHA-256 and GitHub's generated list of merged pull requests, grouped by label
(`.github/release.yml`: protocol changes first, then security, new features, fixes, installer, accessibility,
documentation and other changes; Dependabot and workflow-bot pull requests are left out). Labelling pull requests
when they are merged keeps that list tidy; a pull request that bumps `Session.ProtocolVersion` gets
`protocol-change`, because every player must update together.

An in-game "What's new" display, when there is one, must read its text from `CHANGELOG.md` too (for example from a
copy made at build time), not from a second list.

## Steps

1. **Bump pull request.** On a branch from `main`:
   * set `Version` in `src/Mod.cs` to the new version (`X.Y.Z`, [Semantic Versioning](https://semver.org/));
   * in `CHANGELOG.md`, move the entries under `## [Unreleased]` into a new `## [X.Y.Z] - YYYY-MM-DD` section
     below it, leave `## [Unreleased]` empty, and update the two link lines at the bottom (`[Unreleased]` compares
     from `vX.Y.Z`; add a `[X.Y.Z]` line pointing to the new tag).

   For the first release, 0.1.0, `Mod.Version` and the section already exist: the pull request only adds the date.
   CI runs `tools\release\check-version.ps1`, so a pull request whose `Mod.Version` has no section fails.
2. **Merge** it once CI passes.
3. **Tag the merge commit** and push the tag:

   ```
   git fetch origin
   git tag -a vX.Y.Z -m "MirageNet vX.Y.Z" <merge commit of the bump pull request>
   git push origin vX.Y.Z
   ```
4. **Wait for the `release` workflow** (Actions tab). Its build job checks that the tag is `v` + `Mod.Version` and
   that `CHANGELOG.md` has the section, then runs `tools\check-repo.ps1` and the test-suite, packs the ZIP from that
   tested build, and then runs `tools\test-install.ps1`, `tools\test-build-deps.ps1` and `tools\test-release.ps1`
   (the install test builds `bin\` again, so the ZIP is made before it). Its release job attests the ZIP's build
   provenance and creates the draft. The build job has a read-only token; only the release job, which runs no
   repository code, can write.
5. **Review the draft** (Releases page): the notes, the attached ZIP and its contents. Download the ZIP and verify
   it as a player would (below).
6. **Publish** the draft by hand.

## If a check fails

Only before the release is published:

1. delete the draft release if one was created (`gh release delete vX.Y.Z`, or on the Releases page);
2. delete the tag on GitHub and locally: `git push origin --delete vX.Y.Z` and `git tag -d vX.Y.Z`;
3. fix the problem through a normal pull request, merge it, and tag the new merge commit (step 3 again).

An attestation made by a failed run stays on GitHub. It names that run and that ZIP's hash, so it doesn't vouch for
the ZIP of the new run.

Once a release is published, its tag never moves and is never reused: players and the attestation refer to it. Fix
mistakes with a new patch version.

## Verify a download

Players can check a downloaded ZIP in two ways:

* **Where it was built:** with the [GitHub CLI](https://cli.github.com/),

  ```
  gh attestation verify MirageNet-vX.Y.Z.zip -R goldwalkerrr-khf/MirageNet
  ```

  succeeds only for a ZIP built by a GitHub Actions run of this repository. Adding
  `--signer-workflow goldwalkerrr-khf/MirageNet/.github/workflows/release.yml` also requires the release workflow.
* **That it is complete and unchanged:** the release notes give the ZIP's SHA-256; compare it with
  `Get-FileHash MirageNet-vX.Y.Z.zip` (PowerShell) or `sha256sum MirageNet-vX.Y.Z.zip`. Inside the ZIP,
  `SHA256SUMS.txt` lists the SHA-256 of every other file (`sha256sum -c SHA256SUMS.txt` on Linux). It travels in the
  ZIP, so it shows the extracted files are intact, not who made them; the attestation shows that.

## Reproducibility

What is and isn't reproducible, exactly:

* **The DLL is not bit-for-bit reproducible.** `scripts\build.ps1` uses the C# compiler that ships with the .NET
  Framework (`csc.exe` v4.0.30319, the legacy compiler), so no SDK is needed. That compiler has no `/deterministic`
  or `/pathmap` option and writes a new module ID and timestamp into every build, so two builds of the same sources
  give different `MirageNet.dll` files, and therefore different ZIP hashes.
* **The build id is the same for everyone building the tag.** It is a hash of the files in `src/` (line endings
  ignored), stamped into the DLL by `scripts\build.ps1`. It is what multiplayer compares: players can play together
  when their build ids match, whether they use the release ZIP or built the same tag themselves. It is in the release
  notes and the first line of `MirageNet\logs\MirageNet.log`.
* **The ZIP's layout is stable.** `tools\release\make-package.ps1` writes the entries in a fixed (sorted) order and
  dates every entry with the tag commit's time (or `SOURCE_DATE_EPOCH` when set), so packing the same files again
  with the same .NET version gives the same bytes (`tools\test-release.ps1` checks this). Every file except
  `MirageNet.dll` is the same in every build of the tag; compare them with `SHA256SUMS.txt`.
* **The attestation proves which workflow run built the ZIP**: the repository, the workflow file, the commit and the
  tag. It does not make the build reproducible; it shows where the ZIP came from.
