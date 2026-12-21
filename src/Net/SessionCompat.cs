using System.Text.RegularExpressions;
using MirageNet.Core;

namespace MirageNet.Net
{
    /// <summary>
    /// Whether a listed session (LAN or Steam) can be joined, before joining it: the same checks the host makes in
    /// the handshake, so the lists can show joinable sessions first and the others greyed with the reason.
    /// Adapted from insaniquarium-remastered (MIT).
    /// </summary>
    public static class SessionCompat
    {
        /// <summary>"" when a session with these values can be joined from this install; otherwise why not.</summary>
        public static string WhyNotJoinable(ushort protocol, uint game, string build)
        {
            return WhyNotJoinable(Session.ProtocolVersion, GameBuild.Fingerprint, Mod.BuildId, protocol, game, build);
        }

        /// <summary>"" when the session (protocol, game fingerprint, MirageNet build id) matches ours; otherwise why not.</summary>
        public static string WhyNotJoinable(ushort localProtocol, uint localGame, string localBuild, ushort protocol, uint game, string build)
        {
            if (protocol != localProtocol)
                return (protocol < localProtocol ? "older" : "newer") + " MirageNet protocol (host " + protocol + ", you " + localProtocol + ")";
            if (game != localGame) return "different game version";
            // Hosts from before the build id was listed send none, and other players' text is never shown raw:
            // anything that isn't a build id counts as a different build.
            if (!IsBuildId(build)) return "different MirageNet build (host build unknown)";
            if (build != localBuild) return "different MirageNet build (host " + build + ")";
            return "";
        }

        // Mod.BuildId's format: version, '+', then build.ps1's 12-hex source hash or "unstamped".
        private static readonly Regex BuildIdFormat = new Regex(@"^[0-9]{1,5}(\.[0-9]{1,5}){0,3}\+([0-9a-f]{12}|unstamped)\z", RegexOptions.CultureInvariant);

        /// <summary>True when a received build id has the format MirageNet builds give it.</summary>
        public static bool IsBuildId(string build)
        {
            return build != null && BuildIdFormat.IsMatch(build);
        }
    }
}
