using System;
using System.Runtime.InteropServices;
using MirageNet.Game;

namespace MirageNet.Core
{
    /// <summary>
    /// Verifies that the running executable is the exact build the addresses were made for.
    /// Every hook is gated on this check so that a game update can never cause memory corruption:
    /// on an unknown build the mod stays passive and says so.
    /// </summary>
    public static unsafe class GameBuild
    {
        public static bool IsSupported { get; private set; }
        public static string Description { get; private set; }

        /// <summary>
        /// Short fingerprint of the running executable, exchanged in the network handshake so different game builds
        /// refuse to connect. Outside the game (tests, no Check) it is that of the supported build.
        /// </summary>
        public static uint Fingerprint { get { return _fingerprint; } }

        private static uint _fingerprint = Addresses.PeTimeDateStamp ^ Addresses.PeSizeOfImage;

        public static void Check()
        {
            try
            {
                byte* b = (byte*)Native.ImageBase;
                if (b == null) { Fail("module base not found"); return; }
                if (b[0] != (byte)'M' || b[1] != (byte)'Z') { Fail("module base is not a PE image"); return; }
                int lfanew = *(int*)(b + 0x3C);
                byte* pe = b + lfanew;
                uint timeDateStamp = *(uint*)(pe + 8);
                uint sizeOfImage = *(uint*)(pe + 24 + 56);
                _fingerprint = timeDateStamp ^ sizeOfImage;
                if (timeDateStamp != Addresses.PeTimeDateStamp || sizeOfImage != Addresses.PeSizeOfImage)
                {
                    Fail(string.Format("unsupported executable (timestamp 0x{0:X8}, size 0x{1:X}); expected 0x{2:X8}/0x{3:X}. " +
                                       "The game was probably updated; MirageNet needs new addresses for this build.",
                        timeDateStamp, sizeOfImage, Addresses.PeTimeDateStamp, Addresses.PeSizeOfImage));
                    return;
                }
                foreach (CodeSignature sig in Addresses.Signatures)
                {
                    byte* code = b + sig.Rva;
                    for (int i = 0; i < sig.Bytes.Length; i++)
                    {
                        if (code[i] != sig.Bytes[i])
                        {
                            Fail(string.Format("code signature mismatch at RVA 0x{0:X} (byte {1})", sig.Rva, i));
                            return;
                        }
                    }
                }
                IsSupported = true;
                Description = "Supported build (Steam, PE 0x" + timeDateStamp.ToString("X8") + ")";
                Log.Info("Game build check passed: " + Description + ", image base " + Native.Hex(Native.ImageBase));
            }
            catch (Exception ex)
            {
                Fail("exception during build check: " + ex.Message);
            }
        }

        private static void Fail(string why)
        {
            IsSupported = false;
            Description = "Unsupported build: " + why;
            Log.Warn(Description);
        }
    }
}
