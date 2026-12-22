namespace AcidBoy.Online;

/// <summary>SignalR lobby hub at <see cref="Path"/>. Method names the client invokes on the server.</summary>
public static class LobbyServer
{
    public const string Path = "/hubs/lobby";

    /// <summary>(GameInfo? game) → void. Tells everyone which game this player has loaded.</summary>
    public const string SetGame = "SetGame";
    /// <summary>() → ChannelDto[]</summary>
    public const string ListChannels = "ListChannels";
    /// <summary>(string channelId) → LobbyDto. Leaves the current lobby first.</summary>
    public const string JoinChannel = "JoinChannel";
    /// <summary>(string? password) → LobbyDto. Creates a private room and joins it.</summary>
    public const string CreateRoom = "CreateRoom";
    /// <summary>(string inviteCode, string? password) → LobbyDto</summary>
    public const string JoinRoom = "JoinRoom";
    /// <summary>() → void</summary>
    public const string LeaveLobby = "LeaveLobby";
    /// <summary>(string text) → void. Chat in the current lobby.</summary>
    public const string SendChat = "SendChat";
    /// <summary>(Guid accountId) → Guid challengeId</summary>
    public const string Challenge = "Challenge";
    /// <summary>(Guid challengeId, bool accept) → void</summary>
    public const string RespondToChallenge = "RespondToChallenge";
    /// <summary>(Guid challengeId) → void</summary>
    public const string CancelChallenge = "CancelChallenge";
    /// <summary>(Guid friendId) → void. Invites a friend to the current private room.</summary>
    public const string InviteToRoom = "InviteToRoom";
}

/// <summary>Methods the server invokes on clients.</summary>
public static class LobbyClient
{
    /// <summary>(MemberDto)</summary>
    public const string MemberJoined = "MemberJoined";
    /// <summary>(Guid accountId)</summary>
    public const string MemberLeft = "MemberLeft";
    /// <summary>(MemberDto) a member's game or status changed.</summary>
    public const string MemberUpdated = "MemberUpdated";
    /// <summary>(string target) sent to the joining player's connections when a join starts: member events from here
    /// on are the new lobby's (see <see cref="LobbyEntered"/>). Clients without a handler ignore it.</summary>
    public const string EnteringLobby = "EnteringLobby";
    /// <summary>(LobbyDto) the lobby a join entered, the same as the join's reply, sent to the player's connections
    /// after <see cref="EnteringLobby"/>. A client gets it in order with the member events (a reply can overtake them),
    /// so events between the two belong on top of its member list. Clients without a handler ignore it.</summary>
    public const string LobbyEntered = "LobbyEntered";
    /// <summary>(ChatMessageDto)</summary>
    public const string Chat = "Chat";
    /// <summary>(ChallengeDto)</summary>
    public const string ChallengeReceived = "ChallengeReceived";
    /// <summary>(Guid challengeId, string reason) declined, canceled or expired.</summary>
    public const string ChallengeClosed = "ChallengeClosed";
    /// <summary>(MatchReadyDto)</summary>
    public const string MatchReady = "MatchReady";
    /// <summary>(PresenceDto) a friend's presence changed.</summary>
    public const string PresenceChanged = "PresenceChanged";
    /// <summary>(FriendDto) a friend request arrived or a friendship changed.</summary>
    public const string FriendUpdated = "FriendUpdated";
    /// <summary>(RoomInviteDto)</summary>
    public const string RoomInvite = "RoomInvite";
    /// <summary>(string) a message from the server or a moderator (kicked, muted, banned, channel closed).</summary>
    public const string Notice = "Notice";
}

/// <summary>Limits shared by the server and client.</summary>
public static class LobbyLimits
{
    public const int MaxChatLength = 200;
    public const int RecentChatCount = 50;
    public const int MaxRoomMembers = 8;
    public const int InviteCodeLength = 6;
    public static readonly TimeSpan ChallengeTimeout = TimeSpan.FromSeconds(30);
}
