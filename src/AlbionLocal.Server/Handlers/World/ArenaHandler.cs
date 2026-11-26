using AlbionLocal.Photon;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;

namespace AlbionLocal.Server.Network;

public sealed partial class WorldSession
{
    /// <summary>ArenaRegister (281): player registers for Arena queue from client UI.</summary>
    [Handles(OperationCodes.ArenaRegister, Status = SessionStatus.InWorld)]
    private AlbionResponse? ArenaRegister(ArenaRegisterRequest req)
    {
        if (Player is not { } player) return null;
        if (!world.Arena.Register(player, out var reason))
        {
            ArenaManager.Tell(player, $"Arena registration failed: {reason}");
            return new GenericResponse { ReturnCode = 1 };
        }
        return new GenericResponse();
    }

    /// <summary>ArenaRegisterCancel (283): player cancels Arena registration.</summary>
    [Handles(OperationCodes.ArenaRegisterCancel, Status = SessionStatus.InWorld)]
    private AlbionResponse? ArenaRegisterCancel(ArenaRegisterCancelRequest req)
    {
        if (Player is { } player) world.Arena.Cancel(player, "cancelled from UI");
        return new GenericResponse();
    }

    /// <summary>ArenaLeave (284): player leaves Arena match.</summary>
    [Handles(OperationCodes.ArenaLeave, Status = SessionStatus.InWorld)]
    private AlbionResponse? ArenaLeave(ArenaLeaveRequest req)
    {
        if (Player is { } player) world.Arena.Leave(player, "leave requested from UI");
        return new GenericResponse();
    }

    /// <summary>JoinArenaMatch (285): client accepts invitation to start Arena match.</summary>
    [Handles(OperationCodes.JoinArenaMatch, Status = SessionStatus.InWorld)]
    private AlbionResponse? JoinArenaMatch(JoinArenaMatchRequest req)
    {
        return new GenericResponse();
    }

    /// <summary>DeclineArenaInvitation (286): client declines Arena match invitation.</summary>
    [Handles(OperationCodes.DeclineArenaInvitation, Status = SessionStatus.InWorld)]
    private AlbionResponse? DeclineArenaInvitation(DeclineArenaInvitationRequest req)
    {
        if (Player is { } player) world.Arena.Cancel(player, "invitation declined");
        return new GenericResponse();
    }

    /// <summary>EnteringArenaStart (287): client starts channel into Arena.</summary>
    [Handles(OperationCodes.EnteringArenaStart, Status = SessionStatus.InWorld)]
    private AlbionResponse? EnteringArenaStart(EnteringArenaStartRequest req)
    {
        return new GenericResponse();
    }

    /// <summary>EnteringArenaCancel (288): client cancels channel into Arena.</summary>
    [Handles(OperationCodes.EnteringArenaCancel, Status = SessionStatus.InWorld)]
    private AlbionResponse? EnteringArenaCancel(EnteringArenaCancelRequest req)
    {
        return new GenericResponse();
    }
}
