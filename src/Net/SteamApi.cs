using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using MirageNet.Core;

namespace MirageNet.Net
{
    /// <summary>
    /// Thin wrapper over the Steamworks flat API exported by the game's own steam_api64.dll
    /// (ISteamMatchmaking v009, ISteamNetworkingMessages v002, ISteamUtils v010, ISteamFriends v017, ISteamUser v023).
    /// The game initializes Steam itself; MirageNet only borrows the already-initialized interfaces.
    /// </summary>
    public static unsafe class SteamApi
    {
        private const string Dll = "steam_api64.dll";

        public const int LobbyTypePrivate = 0, LobbyTypeFriendsOnly = 1, LobbyTypePublic = 2;
        public const int SendUnreliableNoNagle = 1;
        public const int SendReliable = 8 | 1 | 32; // Reliable | NoNagle | AutoRestartBrokenSession
        public const int CallbackLobbyCreated = 513;
        public const int CallbackLobbyEnter = 504;
        public const int CallbackLobbyMatchList = 510;
        public const int CallbackGameLobbyJoinRequested = 333;
        public const int CallbackSessionRequest = 1251;

        [StructLayout(LayoutKind.Explicit, Size = 136)]
        public struct NetIdentity
        {
            [FieldOffset(0)] public int Type;
            [FieldOffset(4)] public int Size;
            [FieldOffset(8)] public ulong SteamId64;

            public static NetIdentity FromSteamId(ulong id)
            {
                return new NetIdentity { Type = 16, Size = 8, SteamId64 = id };
            }
        }

        // ---- interface accessors
        [DllImport(Dll)] private static extern IntPtr SteamAPI_SteamUser_v023();
        [DllImport(Dll)] private static extern IntPtr SteamAPI_SteamFriends_v017();
        [DllImport(Dll)] private static extern IntPtr SteamAPI_SteamMatchmaking_v009();
        [DllImport(Dll)] private static extern IntPtr SteamAPI_SteamUtils_v010();
        [DllImport(Dll)] private static extern IntPtr SteamAPI_SteamNetworkingMessages_SteamAPI_v002();
        [DllImport(Dll)] private static extern IntPtr SteamAPI_SteamNetworkingUtils_SteamAPI_v004();

        // ---- user / friends
        [DllImport(Dll)] private static extern ulong SteamAPI_ISteamUser_GetSteamID(IntPtr self);
        [DllImport(Dll)] private static extern IntPtr SteamAPI_ISteamFriends_GetPersonaName(IntPtr self);
        [DllImport(Dll)] private static extern IntPtr SteamAPI_ISteamFriends_GetFriendPersonaName(IntPtr self, ulong id);
        [DllImport(Dll)] private static extern void SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog(IntPtr self, ulong lobby);
        [DllImport(Dll)] [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamFriends_SetRichPresence(IntPtr self, byte[] key, byte[] value);

        // ---- matchmaking
        [DllImport(Dll)] private static extern ulong SteamAPI_ISteamMatchmaking_CreateLobby(IntPtr self, int type, int maxMembers);
        [DllImport(Dll)] private static extern ulong SteamAPI_ISteamMatchmaking_JoinLobby(IntPtr self, ulong lobby);
        [DllImport(Dll)] private static extern void SteamAPI_ISteamMatchmaking_LeaveLobby(IntPtr self, ulong lobby);
        [DllImport(Dll)] private static extern ulong SteamAPI_ISteamMatchmaking_RequestLobbyList(IntPtr self);
        [DllImport(Dll)] private static extern void SteamAPI_ISteamMatchmaking_AddRequestLobbyListStringFilter(IntPtr self, byte[] key, byte[] value, int comparison);
        [DllImport(Dll)] private static extern void SteamAPI_ISteamMatchmaking_AddRequestLobbyListDistanceFilter(IntPtr self, int filter);
        [DllImport(Dll)] private static extern void SteamAPI_ISteamMatchmaking_AddRequestLobbyListResultCountFilter(IntPtr self, int max);
        [DllImport(Dll)] private static extern ulong SteamAPI_ISteamMatchmaking_GetLobbyByIndex(IntPtr self, int index);
        [DllImport(Dll)] private static extern int SteamAPI_ISteamMatchmaking_GetNumLobbyMembers(IntPtr self, ulong lobby);
        [DllImport(Dll)] private static extern ulong SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex(IntPtr self, ulong lobby, int index);
        [DllImport(Dll)] private static extern int SteamAPI_ISteamMatchmaking_GetLobbyMemberLimit(IntPtr self, ulong lobby);
        [DllImport(Dll)] private static extern IntPtr SteamAPI_ISteamMatchmaking_GetLobbyData(IntPtr self, ulong lobby, byte[] key);
        [DllImport(Dll)] [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamMatchmaking_SetLobbyData(IntPtr self, ulong lobby, byte[] key, byte[] value);
        [DllImport(Dll)] private static extern ulong SteamAPI_ISteamMatchmaking_GetLobbyOwner(IntPtr self, ulong lobby);

        // ---- utils (polled call results; no callback registration needed)
        [DllImport(Dll)] [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamUtils_IsAPICallCompleted(IntPtr self, ulong call, out byte failed);
        [DllImport(Dll)] [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamUtils_GetAPICallResult(IntPtr self, ulong call, byte* result, int size, int expectedCallback, out byte failed);

        // ---- networking messages
        [DllImport(Dll)] private static extern int SteamAPI_ISteamNetworkingMessages_SendMessageToUser(IntPtr self, ref NetIdentity remote, byte* data, uint size, int flags, int channel);
        [DllImport(Dll)] private static extern int SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel(IntPtr self, int channel, IntPtr* messages, int max);
        [DllImport(Dll)] [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser(IntPtr self, ref NetIdentity remote);
        [DllImport(Dll)] [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamNetworkingMessages_CloseSessionWithUser(IntPtr self, ref NetIdentity remote);
        [DllImport(Dll)] private static extern void SteamAPI_SteamNetworkingMessage_t_Release(IntPtr message);
        [DllImport(Dll)] private static extern void SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess(IntPtr self);

        // ---- callbacks
        [DllImport(Dll)] private static extern void SteamAPI_RegisterCallback(IntPtr callback, int id);
        [DllImport(Dll)] private static extern void SteamAPI_UnregisterCallback(IntPtr callback);

        private static IntPtr _user, _friends, _matchmaking, _utils, _messages;

        public static bool IsReady { get; private set; }
        public static ulong LocalSteamId { get; private set; }

        /// <summary>Picks up the interfaces once the game has called SteamAPI_Init. Safe to call repeatedly.</summary>
        public static bool TryInit()
        {
            if (IsReady) return true;
            try
            {
                if (Native.GetModuleHandle(Dll) == IntPtr.Zero) return false;
                _user = SteamAPI_SteamUser_v023();
                _friends = SteamAPI_SteamFriends_v017();
                _matchmaking = SteamAPI_SteamMatchmaking_v009();
                _utils = SteamAPI_SteamUtils_v010();
                _messages = SteamAPI_SteamNetworkingMessages_SteamAPI_v002();
                if (_user == IntPtr.Zero || _friends == IntPtr.Zero || _matchmaking == IntPtr.Zero ||
                    _utils == IntPtr.Zero || _messages == IntPtr.Zero)
                    return false;
                LocalSteamId = SteamAPI_ISteamUser_GetSteamID(_user);
                if (LocalSteamId == 0) return false;
                IntPtr netUtils = SteamAPI_SteamNetworkingUtils_SteamAPI_v004();
                if (netUtils != IntPtr.Zero) SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess(netUtils);
                IsReady = true;
                Log.Info("Steam networking ready"); // no Steam ID or name in logs: players share logs publicly
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Steam API not usable: " + ex.Message);
                return false;
            }
        }

        public static string PersonaName()
        {
            return IsReady ? Utf8(SteamAPI_ISteamFriends_GetPersonaName(_friends)) : "";
        }

        public static string FriendName(ulong id)
        {
            return IsReady ? Utf8(SteamAPI_ISteamFriends_GetFriendPersonaName(_friends, id)) : id.ToString();
        }

        public static void OpenInviteDialog(ulong lobby) { SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog(_friends, lobby); }

        public static void SetRichPresence(string key, string value)
        {
            if (IsReady) SteamAPI_ISteamFriends_SetRichPresence(_friends, Z(key), Z(value));
        }

        // ---- lobbies
        public static ulong CreateLobby(int type, int maxMembers) { return SteamAPI_ISteamMatchmaking_CreateLobby(_matchmaking, type, maxMembers); }
        public static ulong JoinLobby(ulong lobby) { return SteamAPI_ISteamMatchmaking_JoinLobby(_matchmaking, lobby); }
        public static void LeaveLobby(ulong lobby) { SteamAPI_ISteamMatchmaking_LeaveLobby(_matchmaking, lobby); }

        public static ulong RequestLobbyList(string key, string value)
        {
            SteamAPI_ISteamMatchmaking_AddRequestLobbyListStringFilter(_matchmaking, Z(key), Z(value), 0);
            SteamAPI_ISteamMatchmaking_AddRequestLobbyListDistanceFilter(_matchmaking, 3 /* worldwide */);
            SteamAPI_ISteamMatchmaking_AddRequestLobbyListResultCountFilter(_matchmaking, 50);
            return SteamAPI_ISteamMatchmaking_RequestLobbyList(_matchmaking);
        }

        public static ulong LobbyByIndex(int i) { return SteamAPI_ISteamMatchmaking_GetLobbyByIndex(_matchmaking, i); }
        public static ulong LobbyOwner(ulong lobby) { return SteamAPI_ISteamMatchmaking_GetLobbyOwner(_matchmaking, lobby); }
        public static int LobbyMemberLimit(ulong lobby) { return SteamAPI_ISteamMatchmaking_GetLobbyMemberLimit(_matchmaking, lobby); }

        public static List<ulong> LobbyMembers(ulong lobby)
        {
            var list = new List<ulong>();
            int n = SteamAPI_ISteamMatchmaking_GetNumLobbyMembers(_matchmaking, lobby);
            for (int i = 0; i < n; i++) list.Add(SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex(_matchmaking, lobby, i));
            return list;
        }

        public static string LobbyData(ulong lobby, string key)
        {
            return Utf8(SteamAPI_ISteamMatchmaking_GetLobbyData(_matchmaking, lobby, Z(key)));
        }

        public static bool SetLobbyData(ulong lobby, string key, string value)
        {
            return SteamAPI_ISteamMatchmaking_SetLobbyData(_matchmaking, lobby, Z(key), Z(value));
        }

        /// <summary>Polls an async call. Returns null while pending, otherwise the raw result struct (or empty on failure).</summary>
        public static byte[] PollCall(ulong call, int callbackId, int size)
        {
            byte failed;
            if (!SteamAPI_ISteamUtils_IsAPICallCompleted(_utils, call, out failed)) return null;
            var buffer = new byte[size];
            fixed (byte* p = buffer)
            {
                if (failed != 0 || !SteamAPI_ISteamUtils_GetAPICallResult(_utils, call, p, size, callbackId, out failed) || failed != 0)
                    return new byte[0];
            }
            return buffer;
        }

        // ---- messages
        public static bool SendTo(ulong steamId, byte[] data, int offset, int count, int flags, int channel)
        {
            var id = NetIdentity.FromSteamId(steamId);
            fixed (byte* p = data)
            {
                return SteamAPI_ISteamNetworkingMessages_SendMessageToUser(_messages, ref id, p + offset, (uint)count, flags, channel) == 1;
            }
        }

        public static void AcceptSession(ulong steamId)
        {
            var id = NetIdentity.FromSteamId(steamId);
            SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser(_messages, ref id);
        }

        public static void CloseSession(ulong steamId)
        {
            var id = NetIdentity.FromSteamId(steamId);
            SteamAPI_ISteamNetworkingMessages_CloseSessionWithUser(_messages, ref id);
        }

        /// <summary>Receives up to 64 messages on a channel and hands each one to the callback (data valid during the call).</summary>
        public static int Receive(int channel, Action<ulong, byte[]> onMessage)
        {
            IntPtr* messages = stackalloc IntPtr[64];
            int n = SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel(_messages, channel, messages, 64);
            for (int i = 0; i < n; i++)
            {
                byte* m = (byte*)messages[i];
                try
                {
                    IntPtr data = *(IntPtr*)m;
                    int size = *(int*)(m + 8);
                    int identityType = *(int*)(m + 16);
                    ulong sender = *(ulong*)(m + 24);
                    if (identityType == 16 && size >= 0 && size <= (1 << 20))
                    {
                        var copy = new byte[size];
                        if (size > 0) Marshal.Copy(data, copy, 0, size);
                        onMessage(sender, copy);
                    }
                }
                finally
                {
                    SteamAPI_SteamNetworkingMessage_t_Release(messages[i]);
                }
            }
            return n;
        }

        // ---- callback registration (CCallbackBase emulation, as done by Steamworks.NET on Windows)
        public sealed class Callback : IDisposable
        {
            [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
            private delegate void RunCallbackFn(IntPtr self, IntPtr param);
            [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
            private delegate void RunCallResultFn(IntPtr self, IntPtr param, byte ioFailure, ulong call);
            [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
            private delegate int SizeFn(IntPtr self);

            private readonly RunCallbackFn _run;
            private readonly RunCallResultFn _runResult;
            private readonly SizeFn _size;
            private readonly IntPtr _vtable;
            private readonly IntPtr _object;
            private readonly int _structSize;
            private readonly Action<IntPtr> _handler;
            private bool _registered;

            public Callback(int callbackId, int structSize, Action<IntPtr> handler)
            {
                _structSize = structSize;
                _handler = handler;
                _run = OnRun;
                _runResult = OnRunResult;
                _size = OnSize;
                // MSVC lays the overloaded Run() virtuals out in reverse declaration order:
                // [0] Run(param, ioFailure, call)  [1] Run(param)  [2] GetCallbackSizeBytes()
                _vtable = Marshal.AllocHGlobal(3 * IntPtr.Size);
                Marshal.WriteIntPtr(_vtable, 0, Marshal.GetFunctionPointerForDelegate(_runResult));
                Marshal.WriteIntPtr(_vtable, IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_run));
                Marshal.WriteIntPtr(_vtable, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_size));
                _object = Marshal.AllocHGlobal(16);
                Marshal.WriteIntPtr(_object, 0, _vtable);
                Marshal.WriteInt64(_object, 8, 0);
                SteamAPI_RegisterCallback(_object, callbackId);
                _registered = true;
            }

            private void OnRun(IntPtr self, IntPtr param) { Dispatch(param); }
            private void OnRunResult(IntPtr self, IntPtr param, byte ioFailure, ulong call) { Dispatch(param); }
            private int OnSize(IntPtr self) { return _structSize; }

            private void Dispatch(IntPtr param)
            {
                try
                {
                    if (param != IntPtr.Zero) _handler(param);
                }
                catch (Exception ex)
                {
                    Log.Error("Steam callback handler failed", ex);
                }
            }

            public void Dispose()
            {
                if (!_registered) return;
                _registered = false;
                try { SteamAPI_UnregisterCallback(_object); } catch { }
                // The native object and vtable are deliberately not freed: Steam may still hold the pointer.
            }
        }

        // ---- string helpers (Steam strings are UTF-8)
        private static byte[] Z(string s)
        {
            byte[] raw = Encoding.UTF8.GetBytes(s ?? "");
            var z = new byte[raw.Length + 1];
            Buffer.BlockCopy(raw, 0, z, 0, raw.Length);
            return z;
        }

        private static string Utf8(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            byte* b = (byte*)p;
            int n = 0;
            while (n < 4096 && b[n] != 0) n++;
            return n == 0 ? "" : new string((sbyte*)b, 0, n, Encoding.UTF8);
        }
    }
}
