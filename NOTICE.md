# Third-party code and credits

MirageNet's own code is MIT ([LICENSE](LICENSE)). Parts of it are adapted from the projects below; their licences
require the notices that follow to stay with the code. One third-party library is shipped unmodified next to
MirageNet.dll (BouncyCastle, below); it is never committed to this repository.

## BouncyCastle.Cryptography

The Bouncy Castle C# cryptography library, <https://www.bouncycastle.org/>, MIT. Used unmodified, as the binary
`BouncyCastle.Cryptography.dll` from the NuGet package `BouncyCastle.Cryptography` (version and SHA-256 pins in
`src/Core/Dependencies.cs`), for the encryption of LAN and direct-IP connections. `scripts/build.ps1` downloads the
package and checks both hashes; the release ZIP carries the DLL with this notice as `THIRD-PARTY-NOTICES.txt`.

```
MIT License (https://opensource.org/licenses/MIT)

Copyright (c) 2000-2026 The Legion of the Bouncy Castle Inc. (https://www.bouncycastle.org).
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute,
sub license, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions: The above copyright notice and this
permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT
OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## Insaniquarium - Remastered Mod

"Insaniquarium - Remastered Mod by undecuple", <https://github.com/undecuple/insaniquarium-remastered>, MIT.
Adapted here: the word filter (`src/Net/WordFilter.cs`, `src/Net/WordList.cs`, from `mods/coop/wordfilter.h` and
`wordfilter.cpp`) and its tests (`tests/WordFilterTests.cs`, from `hosttests/wordfilter_test.cpp`).
Also adapted: the compatibility check for listed sessions (`src/Net/SessionCompat.cs`, from `mods/coop/coop.cpp`),
and the settings file update (`Settings.Update` in `src/Core/Settings.cs`, from `core/core.cpp` `UpdateSettings`).

```
MIT License

Copyright (c) 2026 Insaniquarium - Remastered Mod contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
