namespace Crew.Core.Teams;

/// <summary>How a <see cref="IChatSignal"/> is doing.</summary>
public enum ChatSignalState
{
    /// <summary>Not started, or stopped.</summary>
    Off,
    /// <summary>Starting, or connecting again after a drop.</summary>
    Connecting,
    /// <summary>Connected: changes are heard as they happen.</summary>
    Up,
    /// <summary>Can't connect (<see cref="IChatSignal.Problem"/> says why); it keeps trying, less and less often.</summary>
    Down,
    /// <summary>
    /// Waits for a step only the user or their organisation can take (<see cref="IChatSignal.Problem"/> says which: the
    /// sign-in for it isn't allowed yet, chat not allowed). Quiet: no toast; it tries again now and then, or when asked
    /// (<see cref="IChatSignal.Retry"/>).
    /// </summary>
    NotReady,
}

/// <summary>
/// Something that hears that a Teams chat changed, wherever from: the Crew chat relay (Graph's change notifications,
/// <see cref="ChatRelaySignal"/>) today, maybe Windows' notifications from the Teams app later. It only says which
/// chat changed; <see cref="ChatFeed"/> then reads that chat (one Graph read), so how a change is heard and how it is
/// read stay apart.
/// </summary>
public interface IChatSignal
{
    /// <summary>
    /// A chat changed (a message came, was edited or deleted). Null: something may have changed that wasn't heard
    /// (just connected, back after a drop, Graph says notifications were missed): catch up with one read of the
    /// recent chats.
    /// </summary>
    event Action<string?>? ChatChanged;

    /// <summary><see cref="State"/> or <see cref="Problem"/> changed.</summary>
    event Action? StateChanged;

    ChatSignalState State { get; }

    /// <summary>Why it's down, in words for the user; null when all is well.</summary>
    string? Problem { get; }

    /// <summary>Starts listening (does nothing when already started). Returns at once; it connects in the background.</summary>
    void Start();

    /// <summary>Stops listening.</summary>
    void Stop();

    /// <summary>While it waits to try again (Down, NotReady), tries now: something the user did may have fixed it.</summary>
    void Retry();
}
