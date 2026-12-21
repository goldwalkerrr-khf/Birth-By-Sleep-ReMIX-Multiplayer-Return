using System;
using System.Collections.Generic;
using MirageNet;
using MirageNet.Core;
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
        public readonly List<ulong> Listed = new List<ulong>();
        public readonly Dictionary<string, string> Data = new Dictionary<string, string>(); // "lobby/key" -> value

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

        public bool SetLobbyData(ulong lobby, string key, string value) { Data[lobby + "/" + key] = value; return true; }
        public string LobbyData(ulong lobby, string key)
        {
            string v;
            return Data.TryGetValue(lobby + "/" + key, out v) ? v : "";
        }

        public ulong LobbyOwner(ulong lobby) { return 77; }
        public ulong LobbyByIndex(int i) { return i < Listed.Count ? Listed[i] : 0; }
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
        public void CompleteList(ulong call) { Results[call] = BitConverter.GetBytes(Listed.Count); }

        /// <summary>A listed lobby as a host sets it up; a null value leaves that key out (older hosts).</summary>
        public void AddLobby(ulong lobby, string name, string proto, string game, string mod)
        {
            Listed.Add(lobby);
            Data[lobby + "/" + SteamLobby.KeyName] = name;
            if (proto != null) Data[lobby + "/" + SteamLobby.KeyProto] = proto;
            if (game != null) Data[lobby + "/" + SteamLobby.KeyBuild] = game;
            if (mod != null) Data[lobby + "/" + SteamLobby.KeyModBuild] = mod;
        }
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

    public static void ListShowsWhichLobbiesCanBeJoined()
    {
        var steam = new FakeSteam();
        string proto = Session.ProtocolVersion.ToString();
        string game = GameBuild.Fingerprint.ToString("X8");
        steam.AddLobby(11, "same", proto, game, Mod.BuildId);
        steam.AddLobby(12, "other build", proto, game, "0.0.9+0123456789ab");
        steam.AddLobby(13, "old host", proto, game, null);
        steam.AddLobby(14, "other game", proto, (GameBuild.Fingerprint ^ 1).ToString("X8"), Mod.BuildId);
        steam.AddLobby(15, "junk build", proto, game, "free gems at evil.example");
        var lobby = new SteamLobby(steam);
        List<LobbyInfo> list = null;
        lobby.ListReady += l => list = l;
        lobby.BeginList();
        steam.CompleteList(steam.LastCall);
        lobby.Poll();
        Check(list != null && list.Count == 5, "the lobby list did not arrive with all five lobbies");
        var byName = new Dictionary<string, LobbyInfo>();
        foreach (LobbyInfo l in list) byName[l.Name] = l;
        Check(byName["same"].Compatible && byName["same"].Reason == "", "a same-build lobby is not joinable: " + byName["same"].Reason);
        Check(!byName["other build"].Compatible && byName["other build"].Reason.Contains("different MirageNet build (host 0.0.9+0123456789ab)"),
            "a different-build lobby was not greyed with the reason: '" + byName["other build"].Reason + "'");
        Check(!byName["old host"].Compatible && byName["old host"].Reason.Contains("different MirageNet build"),
            "a lobby without a build id was not greyed: '" + byName["old host"].Reason + "'");
        Check(!byName["junk build"].Compatible && byName["junk build"].Reason == "different MirageNet build (host build unknown)",
            "a lobby's arbitrary build text was shown: '" + byName["junk build"].Reason + "'");
        Check(!byName["other game"].Compatible && byName["other game"].Reason.Contains("different game version"),
            "a lobby on another game version was not greyed: '" + byName["other game"].Reason + "'");

        // A lobby we create carries our build id for others' lists.
        lobby.BeginCreate(true, 3, "mine", "Lobby");
        steam.CompleteCreate(steam.LastCall, 21);
        lobby.Poll();
        Check(steam.LobbyData(21, SteamLobby.KeyModBuild) == Mod.BuildId, "a created lobby does not carry the MirageNet build id");
    }
}
