using System;
using System.Collections.Generic;
using MirageNet.Net;

/// <summary>Steam lobby call handling, driven by a fake Steam: cancelled and overlapping lobby requests.</summary>
internal static class SteamLobbyTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    /// <summary>Hands out call ids and returns whatever result the test has set for a call (null = still running).</summary>
    private sealed class FakeSteam : ISteamLobbyApi
    {
        private ulong _nextCall = 100;
        public ulong LastCall;
        public readonly Dictionary<ulong, byte[]> Results = new Dictionary<ulong, byte[]>();
        public readonly List<ulong> Left = new List<ulong>();

        private ulong NewCall() { LastCall = _nextCall++; return LastCall; }

        public ulong CreateLobby(int type, int maxMembers) { return NewCall(); }
        public ulong RequestLobbyList(string key, string value) { return NewCall(); }
        public ulong JoinLobby(ulong lobby) { return NewCall(); }
        public void LeaveLobby(ulong lobby) { Left.Add(lobby); }

        public byte[] PollCall(ulong call, int callbackId, int size)
        {
            byte[] r;
            return Results.TryGetValue(call, out r) ? r : null;
        }

        public bool SetLobbyData(ulong lobby, string key, string value) { return true; }
        public string LobbyData(ulong lobby, string key) { return ""; }
        public ulong LobbyOwner(ulong lobby) { return 77; }
        public ulong LobbyByIndex(int i) { return 0; }
        public int LobbyMemberLimit(ulong lobby) { return 3; }
        public List<ulong> LobbyMembers(ulong lobby) { return new List<ulong>(); }
        public string PersonaName() { return "host"; }

        // LobbyCreated_t { EResult result; CSteamID lobby; }
        public void CompleteCreate(ulong call, ulong lobby)
        {
            var r = new byte[16];
            BitConverter.GetBytes(1).CopyTo(r, 0);
            BitConverter.GetBytes(lobby).CopyTo(r, 8);
            Results[call] = r;
        }

        // LobbyEnter_t { CSteamID lobby; uint32 permissions; bool locked; uint32 response; }
        public void CompleteJoin(ulong call, ulong lobby)
        {
            var r = new byte[24];
            BitConverter.GetBytes(lobby).CopyTo(r, 0);
            BitConverter.GetBytes(1u).CopyTo(r, 16);
            Results[call] = r;
        }

        // LobbyMatchList_t { uint32 count; }
        public void CompleteList(ulong call) { Results[call] = new byte[4]; }
    }

    private sealed class Counts
    {
        public int Created, Entered, Lists;
    }

    private static Counts Watch(SteamLobby lobby)
    {
        var c = new Counts();
        lobby.Created += id => c.Created++;
        lobby.Entered += (id, owner) => c.Entered++;
        lobby.ListReady += list => c.Lists++;
        return c;
    }

    public static void LeaveCancelsPendingCalls()
    {
        // Pending create, then the player leaves (or hosts / joins over LAN, which leaves first).
        var steam = new FakeSteam();
        var lobby = new SteamLobby(steam);
        Counts c = Watch(lobby);
        lobby.BeginCreate(true, 3, "test", "Lobby");
        ulong create = steam.LastCall;
        lobby.Leave();
        steam.CompleteCreate(create, 1001);
        lobby.Poll();
        Check(c.Created == 0, "a cancelled create still fired Created");
        Check(lobby.LobbyId == 0 && !lobby.IsOwner, "a cancelled create was adopted as the current lobby");
        Check(steam.Left.Contains(1001), "the lobby Steam created after the cancel was not left");
        Check(!lobby.Busy, "still busy after the cancelled create finished");

        // Same for a pending join.
        lobby.BeginJoin(2002);
        ulong join = steam.LastCall;
        lobby.Leave();
        steam.CompleteJoin(join, 2002);
        lobby.Poll();
        Check(c.Entered == 0, "a cancelled join still fired Entered");
        Check(lobby.LobbyId == 0, "a cancelled join was adopted as the current lobby");
        Check(steam.Left.Contains(2002), "the lobby Steam entered after the cancel was not left");

        // A create replaced by a join: the create's lobby is left, the join goes through.
        lobby.BeginCreate(false, 3, "test", "Lobby");
        create = steam.LastCall;
        lobby.BeginJoin(3003);
        join = steam.LastCall;
        steam.CompleteJoin(join, 3003);
        lobby.Poll();
        steam.CompleteCreate(create, 1004);
        lobby.Poll();
        Check(c.Created == 0, "a replaced create fired Created");
        Check(c.Entered == 1 && lobby.LobbyId == 3003, "the join that replaced a create was not adopted");
        Check(steam.Left.Contains(1004) && !steam.Left.Contains(3003), "the replaced create's lobby was not the one left");
    }

    public static void RefreshKeepsPendingCalls()
    {
        // Pending create, then the lobby list is refreshed: both results are handled.
        var steam = new FakeSteam();
        var lobby = new SteamLobby(steam);
        Counts c = Watch(lobby);
        lobby.BeginCreate(true, 3, "test", "Lobby");
        ulong create = steam.LastCall;
        lobby.BeginList();
        ulong list = steam.LastCall;
        steam.CompleteList(list);
        lobby.Poll();
        steam.CompleteCreate(create, 1001);
        lobby.Poll();
        Check(c.Lists == 1, "the lobby list never arrived");
        Check(c.Created == 1 && lobby.LobbyId == 1001 && lobby.IsOwner, "a refresh dropped the pending create");
        Check(!lobby.Busy, "still busy after both calls finished");

        // Pending join, then a refresh.
        steam = new FakeSteam();
        lobby = new SteamLobby(steam);
        c = Watch(lobby);
        lobby.BeginJoin(2002);
        ulong join = steam.LastCall;
        lobby.BeginList();
        list = steam.LastCall;
        steam.CompleteJoin(join, 2002);
        steam.CompleteList(list);
        lobby.Poll();
        Check(c.Entered == 1 && lobby.LobbyId == 2002, "a refresh dropped the pending join");
        Check(c.Lists == 1, "the lobby list never arrived after a join");
        Check(steam.Left.Count == 0, "a lobby was left that should have been kept");
    }
}
