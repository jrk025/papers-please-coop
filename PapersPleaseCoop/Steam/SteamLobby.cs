using System;

namespace PapersPleaseCoop.Steam;

/// Friends-only Steam lobby. Async results (LobbyCreated_t, LobbyEnter_t) are polled via ISteamUtils.
internal sealed class SteamLobby
{
    public enum State { Idle, Creating, Joining, InLobby, Failed }
    const int LobbyCreatedId = 513, LobbyCreatedSize = 16;
    const int LobbyEnterId = 504, LobbyEnterSize = 24;
    const int EResultOK = 1, EnterSuccess = 1;
    public const string TagKey = "pp_coop", TagVersion = "3";

    public State Current { get; private set; } = State.Idle;
    public ulong LobbyId { get; private set; }
    public bool IsOwner { get; private set; }
    public string Error { get; private set; } = "";

    ulong call;
    double started;
    readonly Action<string> log;

    public SteamLobby(Action<string> log) { this.log = log; }

    public void Create(double now)
    {
        call = SteamApi.CreateLobby(3);
        SteamPeek.Watch(call, LobbyCreatedId, LobbyCreatedSize);
        started = now; IsOwner = true; Current = State.Creating;
        log($"CreateLobby requested (call {call})");
    }

    public void Join(ulong lobby, double now)
    {
        call = SteamApi.JoinLobby(lobby);
        SteamPeek.Watch(call, LobbyEnterId, LobbyEnterSize);
        started = now; IsOwner = false; Current = State.Joining;
        log($"JoinLobby {lobby} requested (call {call})");
    }

    public void Update(double now)
    {
        if (Current == State.Creating)
        {
            var r = SteamApi.PollCall(call, LobbyCreatedId, LobbyCreatedSize);
            if (r == null) { if (now - started > 15) Fail("Steam did not answer the lobby request"); return; }
            var (ok, d) = r.Value;
            int result = d == null ? 0 : BitConverter.ToInt32(d, 0);
            if (!ok || result != EResultOK) { Fail($"Could not create lobby (EResult {result})"); return; }
            LobbyId = BitConverter.ToUInt64(d, 8);
            SteamApi.SetLobbyData(LobbyId, TagKey, TagVersion);
            SteamApi.SetLobbyData(LobbyId, "pp_coop_host", SteamApi.MyName);
            Current = State.InLobby;
            log($"lobby created: {LobbyId}");
        }
        else if (Current == State.Joining)
        {
            var r = SteamApi.PollCall(call, LobbyEnterId, LobbyEnterSize);
            if (r == null) { if (now - started > 15) Fail("Steam did not answer the join request"); return; }
            var (ok, d) = r.Value;
            uint resp = d == null ? 0 : BitConverter.ToUInt32(d, 16);
            if (!ok || resp != EnterSuccess) { Fail($"Could not join lobby (response {resp})"); return; }
            LobbyId = BitConverter.ToUInt64(d, 0);
            string tag = SteamApi.GetLobbyData(LobbyId, TagKey);
            if (tag != TagVersion)
            {
                SteamApi.LeaveLobby(LobbyId); LobbyId = 0;
                Fail(tag.Length == 0 ? "That lobby is not a co-op lobby" : $"Host uses another mod version (lobby v{tag}, you v{TagVersion})");
                return;
            }
            Current = State.InLobby;
            log($"joined lobby {LobbyId}, owner {SteamApi.LobbyOwner(LobbyId)}");
        }
    }

    public void Leave()
    {
        if (LobbyId != 0) { SteamApi.LeaveLobby(LobbyId); log($"left lobby {LobbyId}"); }
        LobbyId = 0; Current = State.Idle; IsOwner = false;
    }

    public bool FailedWhileCreating;
    void Fail(string why) { FailedWhileCreating = Current == State.Creating; Error = why; Current = State.Failed; log(why); }
    public void ClearError() { if (Current == State.Failed) { Current = State.Idle; Error = ""; } }
}
