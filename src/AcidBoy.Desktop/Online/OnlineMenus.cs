using System.Globalization;
using AcidBoy.Desktop.Ui;
using AcidBoy.Online;

namespace AcidBoy.Desktop.Online;

/// <summary>The "Online" menu screens: sign-in, channels, private rooms, friends and match history.</summary>
internal sealed class OnlineMenus(OnlineClient client, MenuSystem menu, Settings settings, bool serverOverridden, Action<string> showMessage,
    Action openChat, Func<string?> currentLink, Action unplug)
{
    private Guid? Me => client.Account?.Id;

    public MenuScreen CreateRoot() => new LiveMenuScreen("Online", () => client.Version, BuildRoot)
    {
        Status = RootStatus,
        Shown = () =>
        {
            if (client.State is OnlineState.SignedOut or OnlineState.Offline && client.Providers.Count == 0) client.LoadProviders();
        },
        Closing = () => settings.Save(),
    };

    private string RootStatus() => client.State switch
    {
        OnlineState.SignedOut => client.LastError ?? $"Not signed in  ({client.Server.Authority})",
        OnlineState.SigningIn => "Signing in... finish in your browser",
        OnlineState.Connecting => $"Connecting to {client.Server.Authority}...",
        OnlineState.Online => $"Online as {client.Account?.DisplayName}  ({client.Server.Authority})",
        OnlineState.Offline => client.LastError ?? "Offline",
        _ => "",
    };

    private void BuildRoot(List<MenuItem> items)
    {
        switch (client.State)
        {
            case OnlineState.SigningIn or OnlineState.Connecting:
                items.Add(new MenuItem { Label = "Cancel", Activate = client.CancelSignIn });
                return;

            case OnlineState.SignedOut or OnlineState.Offline:
                if (client.State == OnlineState.Offline)
                    items.Add(new MenuItem { Label = "Reconnect", Hint = "Try the server again", Activate = client.Reconnect });
                foreach (var provider in client.Providers)
                {
                    var p = provider;
                    items.Add(new MenuItem
                    {
                        Label = $"Sign in with {p.Name}",
                        Hint = p.Id == AuthProviders.Dev ? "Development servers only: just pick a name" : "Opens your web browser",
                        Activate = () =>
                        {
                            if (p.Id == AuthProviders.Dev)
                                menu.Push(new TextInputScreen("Sign in", "Name", "", "Any name; the same name signs in to the same account",
                                    name =>
                                    {
                                        if (name.Length < 2) return "At least 2 characters";
                                        client.SignInDev(name);
                                        return null;
                                    }, maxLength: 32));
                            else
                                client.SignIn(p.Id, new OAuthLoopback());
                        },
                    });
                }
                if (client.Providers.Count == 0)
                    items.Add(new MenuItem { Label = "Retry", Hint = "Ask the server for its sign-in options again", Activate = client.LoadProviders });
                items.Add(new MenuItem
                {
                    Label = "Server",
                    Value = () => client.Server.Authority,
                    Hint = serverOverridden ? "Set with --server for this run" : "The AcidBoy Online server to use",
                    Enabled = () => !serverOverridden,
                    Activate = () => menu.Push(new TextInputScreen("Server", "Address", settings.OnlineServerUrl,
                        "e.g. acidboy.example.com or http://localhost:5280", text =>
                        {
                            if (Settings.ParseServerUrl(text) is not { } uri) return "Enter a server address";
                            settings.OnlineServerUrl = uri.AbsoluteUri;
                            settings.Save();
                            client.SetServer(uri);
                            client.LoadProviders();
                            return null;
                        })),
                });
                return;
        }

        // Online
        if (currentLink() is not null)
            items.Add(new MenuItem
            {
                Label = "Unplug link cable",
                Value = () => currentLink() ?? "",
                Hint = "End the current link; the other player is told you left",
                Activate = unplug,
            });
        foreach (var challenge in client.IncomingChallenges)
        {
            var c = challenge;
            items.Add(new MenuItem { Label = $"Challenge from {c.From.DisplayName}...", Activate = () => menu.Push(CreateChallengeScreen(c)) });
        }
        if (client.OutgoingChallenge is { } outgoing)
            items.Add(new MenuItem { Label = $"Cancel challenge to {outgoing.To.DisplayName}", Activate = client.CancelChallenge });
        if (client.Lobby is { } lobby)
            items.Add(new MenuItem { Label = $"Back to {lobby.Name}...", Activate = () => menu.Push(CreateLobbyScreen()) });

        items.Add(new MenuItem
        {
            Label = "Channels...",
            Hint = "Public lobbies: meet players and challenge them to link up",
            Activate = () => menu.Push(CreateChannelsScreen()),
        });
        items.Add(new MenuItem
        {
            Label = "Private room...",
            Hint = "Create a room and share its invite code, or join one",
            Activate = () => menu.Push(CreatePrivateRoomScreen()),
        });
        items.Add(new MenuItem
        {
            Label = "Friends...",
            Value = () => FriendsSummary(),
            Activate = () => menu.Push(CreateFriendsScreen()),
        });
        items.Add(new MenuItem
        {
            Label = "Match history...",
            Hint = "Who you linked with, when, and who won",
            Activate = () => menu.Push(CreateHistoryScreen()),
        });
        items.Add(new MenuItem
        {
            Label = "My records...",
            Hint = "Your wins, losses and draws in each game",
            Activate = () => menu.Push(CreateRecordsScreen()),
        });
        items.Add(new MenuItem
        {
            Label = "Leaderboards...",
            Hint = "The top players in each game",
            Activate = () => menu.Push(CreateLeaderboardGamesScreen()),
        });
        items.Add(new MenuItem
        {
            Label = "Sign out",
            Activate = () =>
            {
                client.SignOut();
                client.LoadProviders();
                showMessage("Signed out");
            },
        });
    }

    private string FriendsSummary()
    {
        int requests = client.Friends.Count(f => f.Status == FriendshipStatus.Pending && f.Incoming);
        int online = client.Friends.Count(f => f.Status == FriendshipStatus.Accepted && f.Presence != PresenceStatus.Offline);
        return requests > 0 ? $"{requests} request{(requests == 1 ? "" : "s")}" : $"{online} online";
    }

    // ------------------------------------------------------------------ channels & rooms

    private MenuScreen CreateChannelsScreen() => new LiveMenuScreen("Channels", () => client.Version, items =>
    {
        foreach (var channel in client.Channels)
        {
            var c = channel;
            items.Add(new MenuItem
            {
                Label = c.Name,
                Value = () => c.MemberCount == 1 ? "1 player" : $"{c.MemberCount} players",
                Hint = c.Description,
                Activate = () => client.JoinChannel(c.Id, () => menu.Push(CreateLobbyScreen())),
            });
        }
        if (client.Channels.Count == 0) items.Add(new MenuItem { Label = "Loading...", Enabled = () => false });
        items.Add(new MenuItem { Label = "Refresh", Activate = client.LoadChannels });
    })
    {
        Shown = client.LoadChannels,
        CloseWhen = () => !client.IsOnline,
    };

    private MenuScreen CreatePrivateRoomScreen()
    {
        var screen = new MenuScreen("Private room") { Status = () => "Only players with the invite code can join" };
        screen.Items.Add(new MenuItem
        {
            Label = "Create room",
            Activate = () => client.CreateRoom(null, () => menu.Push(CreateLobbyScreen())),
        });
        screen.Items.Add(new MenuItem
        {
            Label = "Create room with password...",
            Activate = () => menu.Push(new TextInputScreen("Create room", "Password", "", "Players need the invite code and this password",
                password =>
                {
                    if (password.Length == 0) return "Enter a password";
                    client.CreateRoom(password, () => menu.Push(CreateLobbyScreen()));
                    return null;
                }, maxLength: 32)),
        });
        screen.Items.Add(new MenuItem
        {
            Label = "Join with invite code...",
            Activate = () => menu.Push(new TextInputScreen("Join room", "Invite code", "", "The 6-character code from the room's owner",
                code =>
                {
                    if (code.Length != LobbyLimits.InviteCodeLength) return $"Invite codes have {LobbyLimits.InviteCodeLength} characters";
                    JoinRoom(code, null);
                    return null;
                }, maxLength: LobbyLimits.InviteCodeLength)),
        });
        return screen;
    }

    /// <summary>Joins a room, asking for its password if it has one.</summary>
    public void JoinRoom(string code, string? password) =>
        client.JoinRoom(code, password, () => menu.Push(CreateLobbyScreen()), error =>
        {
            if (error.Contains("password", StringComparison.OrdinalIgnoreCase))
                menu.Push(new TextInputScreen("Join room", "Password", "", password is null ? "This room has a password" : error, text =>
                {
                    JoinRoom(code, text);
                    return null;
                }, maxLength: 32));
            else showMessage(error);
        });

    /// <summary>The channel or room the player is in: chat, players, challenges.</summary>
    private MenuScreen CreateLobbyScreen()
    {
        string target = client.Lobby?.Target ?? "";
        return new LiveMenuScreen(client.Lobby?.Name ?? "Lobby", () => client.Version, BuildLobby)
        {
            LiveTitle = () => client.Lobby?.Name ?? "Lobby",
            Status = () => client.Lobby is { InviteCode: { } code } lobby
                ? $"Invite code: {code}{(lobby.HasPassword ? "  (password protected)" : "")}"
                : $"{client.Members.Count} player{(client.Members.Count == 1 ? "" : "s")} here",
            CloseWhen = () => client.Lobby?.Target != target,
        };
    }

    private void BuildLobby(List<MenuItem> items)
    {
        if (client.Lobby is not { } lobby) return;

        items.Add(new MenuItem
        {
            Label = "Chat",
            Value = () => client.Chat.Count(c => !OnlineClient.IsNotice(c)) is var n and > 0 ? $"{n} message{(n == 1 ? "" : "s")}" : "",
            Hint = "Opens the chat over the game, which keeps running (chat key: T by default)",
            Activate = openChat,
        });

        foreach (var member in client.Members.OrderBy(m => m.AccountId == Me ? 0 : 1).ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var m = member;
            bool me = m.AccountId == Me;
            items.Add(new MenuItem
            {
                Label = me ? $"{m.DisplayName} (you)" : m.DisplayName,
                Value = () => m.Status == PresenceStatus.InMatch ? "Linked" : m.Game?.Title is { Length: > 0 } title ? title : "No game",
                Hint = me ? null : "Challenge to link, or add as a friend",
                Enabled = () => !me,
                Activate = () => menu.Push(CreatePlayerScreen(new AccountDto(m.AccountId, m.DisplayName, null), m.Status)),
            });
        }

        if (lobby.InviteCode is not null)
            items.Add(new MenuItem
            {
                Label = "Invite a friend...",
                Enabled = () => client.Friends.Any(f => f.Status == FriendshipStatus.Accepted && f.Presence != PresenceStatus.Offline),
                Activate = () => menu.Push(CreateInviteScreen()),
            });
        items.Add(new MenuItem
        {
            Label = lobby.InviteCode is null ? "Leave channel" : "Leave room",
            Activate = client.LeaveLobby,
        });
    }

    private MenuScreen CreateInviteScreen() => new LiveMenuScreen("Invite a friend", () => client.Version, items =>
    {
        foreach (var friend in client.Friends.Where(f => f.Status == FriendshipStatus.Accepted && f.Presence != PresenceStatus.Offline))
        {
            var f = friend;
            items.Add(new MenuItem
            {
                Label = f.Account.DisplayName,
                Activate = () =>
                {
                    client.InviteToRoom(f.Account);
                    menu.Pop();
                },
            });
        }
    });

    /// <summary>What to do with another player: challenge, befriend, invite.</summary>
    private MenuScreen CreatePlayerScreen(AccountDto player, PresenceStatus status)
    {
        var screen = new LiveMenuScreen(player.DisplayName, () => client.Version, items =>
        {
            var friendship = client.Friends.FirstOrDefault(f => f.Account.Id == player.Id);
            items.Add(new MenuItem
            {
                Label = "Challenge to link",
                Hint = currentLink() is null ? "Ask to connect your link cables (for trades, battles, versus games)"
                    : "Unplug your current link first (Online > Unplug link cable)",
                Enabled = () => client.IsOnline && status != PresenceStatus.InMatch && client.OutgoingChallenge is null && currentLink() is null,
                Activate = () =>
                {
                    client.Challenge(player);
                    menu.Pop();
                },
            });
            if (friendship is null)
                items.Add(new MenuItem { Label = "Add friend", Activate = () => client.AddFriend(player) });
            else if (friendship.Status == FriendshipStatus.Pending && friendship.Incoming)
                items.Add(new MenuItem { Label = "Accept friend request", Activate = () => client.AddFriend(player) });
            if (friendship is { Status: FriendshipStatus.Accepted } && client.Lobby?.InviteCode is not null)
                items.Add(new MenuItem
                {
                    Label = "Invite to my room",
                    Enabled = () => friendship.Presence != PresenceStatus.Offline,
                    Activate = () => client.InviteToRoom(player),
                });
            if (friendship is not null)
                items.Add(new MenuItem
                {
                    Label = friendship.Status == FriendshipStatus.Accepted ? "Remove friend"
                        : friendship.Incoming ? "Decline friend request" : "Cancel friend request",
                    Activate = () =>
                    {
                        client.RemoveFriend(player);
                        menu.Pop();
                    },
                });
        });
        return screen;
    }

    // ------------------------------------------------------------------ friends

    private MenuScreen CreateFriendsScreen() => new LiveMenuScreen("Friends", () => client.Version, items =>
    {
        items.Add(new MenuItem
        {
            Label = "Find a player...",
            Activate = () => menu.Push(new TextInputScreen("Find a player", "Name", "", "At least 2 letters of their name", name =>
            {
                if (name.Length < 2) return "At least 2 characters";
                client.SearchPlayers(name, found => menu.Push(CreateSearchResults(name, found)));
                return null;
            }, maxLength: 32)),
        });

        foreach (var friend in client.Friends
                     .OrderBy(f => f.Status == FriendshipStatus.Pending && f.Incoming ? 0 : f.Status == FriendshipStatus.Accepted ? 1 : 2)
                     .ThenBy(f => f.Presence == PresenceStatus.Offline ? 1 : 0)
                     .ThenBy(f => f.Account.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var f = friend;
            items.Add(new MenuItem
            {
                Label = f.Account.DisplayName,
                Value = () => f.Status == FriendshipStatus.Pending
                    ? (f.Incoming ? "Wants to be friends" : "Request sent")
                    : f.Presence switch { PresenceStatus.Online => "Online", PresenceStatus.InMatch => "Linked", _ => "Offline" },
                Activate = () => menu.Push(CreatePlayerScreen(f.Account, f.Presence)),
            });
        }
        if (client.Friends.Count == 0)
            items.Add(new MenuItem { Label = "No friends yet: add players you meet in channels", Enabled = () => false });
    })
    {
        Shown = client.LoadFriends,
        CloseWhen = () => !client.IsOnline,
    };

    private MenuScreen CreateSearchResults(string name, IReadOnlyList<AccountDto> found)
    {
        var screen = new MenuScreen($"Players named \"{name}\"");
        foreach (var player in found)
        {
            var p = player;
            screen.Items.Add(new MenuItem
            {
                Label = p.DisplayName,
                Hint = "Send a friend request",
                Enabled = () => client.Friends.All(f => f.Account.Id != p.Id),
                Activate = () =>
                {
                    client.AddFriend(p);
                    menu.Pop();
                },
            });
        }
        if (found.Count == 0) screen.Items.Add(new MenuItem { Label = "Nobody found", Enabled = () => false });
        return screen;
    }

    // ------------------------------------------------------------------ history

    private MenuScreen CreateHistoryScreen() => new LiveMenuScreen("Match history", () => client.Version, items =>
    {
        foreach (var match in client.History)
        {
            var m = match;
            items.Add(new MenuItem
            {
                Label = $"{Badge(m.Outcome)}{m.Opponent.DisplayName} - {GameName(m)}",
                Value = () => $"{Score(m)}{m.StartedAt.ToLocalTime().ToString("MMM d HH:mm", CultureInfo.InvariantCulture)}",
                Hint = $"{OutcomeText(m)} · {Outcome(m)} · {Duration(m)}",
                Activate = () => client.LoadMatch(m.MatchId, detail => menu.Push(CreateMatchScreen(detail))),
            });
        }
        if (client.History.Count == 0) items.Add(new MenuItem { Label = "No matches yet", Enabled = () => false });
    })
    {
        Shown = client.LoadHistory,
        CloseWhen = () => !client.IsOnline,
    };

    private MenuScreen CreateMatchScreen(MatchDetailDto detail)
    {
        var match = detail.Summary;
        var screen = new MenuScreen($"vs {match.Opponent.DisplayName}")
        {
            Status = () => $"{OutcomeText(match)}{(match.Outcome is MatchOutcome.Won or MatchOutcome.Lost or MatchOutcome.Draw ? $" {match.Wins}-{match.Losses}" : "")}  ·  {GameName(match)}",
        };
        void Info(string label, string value) =>
            screen.Items.Add(new MenuItem { Label = label, Value = () => value, Enabled = () => false });

        Info("Your game", match.GameTitle.Length > 0 ? match.GameTitle : "none");
        Info("Their game", match.OpponentGameTitle.Length > 0 ? match.OpponentGameTitle : "none");
        Info("Started", match.StartedAt.ToLocalTime().ToString("MMM d HH:mm", CultureInfo.InvariantCulture));
        Info("Length", Duration(match));
        Info("Ended", detail.EndedBy is { } by && match.EndReason is not null
            ? $"{Outcome(match)} ({(by.Id == client.Account?.Id ? "you" : by.DisplayName)})" : Outcome(match));
        foreach (var result in match.Results)
            screen.Items.Add(new MenuItem
            {
                Label = MatchResults.Describe(result, match),
                Value = () => result.Verified ? "Verified" : "One side only",
                Hint = result.Verified ? "Both emulators saw the same result" : "Only one emulator reported this; it doesn't count",
                Enabled = () => false,
            });
        if (match.Results.Count == 0) Info("No rounds, battles or trades recorded", "");
        if (client.Friends.All(f => f.Account.Id != match.Opponent.Id))
            screen.Items.Add(new MenuItem { Label = $"Add {match.Opponent.DisplayName} as a friend", Activate = () => client.AddFriend(match.Opponent) });
        return screen;
    }

    private MenuScreen CreateRecordsScreen() => new LiveMenuScreen("My records", () => client.Version, items =>
    {
        foreach (var record in client.Records)
        {
            var r = record;
            int played = r.Wins + r.Losses + r.Draws;
            items.Add(new MenuItem
            {
                Label = r.GameName,
                Value = () => $"{r.Wins}W {r.Losses}L {r.Draws}D",
                Hint = $"{played} match{(played == 1 ? "" : "es")}, rounds {r.RoundsWon}-{r.RoundsLost}, last played {r.LastPlayedAt.ToLocalTime():MMM d}",
                Activate = () => client.LoadLeaderboard(r.GameKey, board => menu.Push(CreateLeaderboardScreen(board))),
            });
        }
        if (client.Records.Count == 0)
            items.Add(new MenuItem { Label = "No results yet: win a verified match in a supported game", Enabled = () => false });
    })
    {
        Shown = client.LoadRecords,
        CloseWhen = () => !client.IsOnline,
    };

    private MenuScreen CreateLeaderboardGamesScreen() => new LiveMenuScreen("Leaderboards", () => client.Version, items =>
    {
        foreach (var game in client.LeaderboardGames)
        {
            var g = game;
            items.Add(new MenuItem
            {
                Label = g.GameName,
                Value = () => $"{g.Players} player{(g.Players == 1 ? "" : "s")}",
                Activate = () => client.LoadLeaderboard(g.GameKey, board => menu.Push(CreateLeaderboardScreen(board))),
            });
        }
        if (client.LeaderboardGames.Count == 0) items.Add(new MenuItem { Label = "No results yet", Enabled = () => false });
    })
    {
        Shown = client.LoadLeaderboardGames,
        CloseWhen = () => !client.IsOnline,
    };

    private MenuScreen CreateLeaderboardScreen(LeaderboardDto board)
    {
        var screen = new MenuScreen($"{board.GameName} leaderboard") { Status = () => "Ranked by verified match wins" };
        foreach (var entry in board.Entries)
        {
            var e = entry;
            bool me = e.Player.Id == client.Account?.Id;
            screen.Items.Add(new MenuItem
            {
                Label = $"{e.Rank}. {e.Player.DisplayName}{(me ? "  (you)" : "")}",
                Value = () => $"{e.Wins}W {e.Losses}L {e.Draws}D  {e.WinRate:P0}",
                Enabled = () => !me,
                Activate = () => menu.Push(CreatePlayerScreen(e.Player, PresenceStatus.Offline)),
            });
        }
        if (board.Entries.Count == 0) screen.Items.Add(new MenuItem { Label = "Nobody yet", Enabled = () => false });
        return screen;
    }

    private static string GameName(MatchSummaryDto match) =>
        match.GameKey is { } key ? GameKeys.NameOf(key) : match.GameTitle.Length > 0 ? match.GameTitle : "no game";

    private static string Badge(MatchOutcome outcome) => outcome switch
    {
        MatchOutcome.Won => "[W] ",
        MatchOutcome.Lost => "[L] ",
        MatchOutcome.Draw => "[D] ",
        _ => "",
    };

    private static string Score(MatchSummaryDto match) =>
        match.Outcome == MatchOutcome.Undecided && match.Wins + match.Losses + match.Draws == 0 ? "" : $"{match.Wins}-{match.Losses}  ";

    private static string OutcomeText(MatchSummaryDto match) => match.Outcome switch
    {
        MatchOutcome.Won => "You won",
        MatchOutcome.Lost => "You lost",
        MatchOutcome.Draw => "Draw",
        _ => match.Results.Count > 0 ? "No verified winner" : "No winner recorded",
    };

    private static string Duration(MatchSummaryDto match)
    {
        if (match.EndedAt is not { } ended) return "in progress";
        var length = ended - match.StartedAt;
        return length.TotalHours >= 1 ? $"{(int)length.TotalHours}h {length.Minutes:D2}m" : $"{length.Minutes}m {length.Seconds:D2}s";
    }

    private static string Outcome(MatchSummaryDto match) => match.EndReason switch
    {
        null => "Still linked",
        MatchEndReason.Clean => "Ended normally",
        MatchEndReason.Disconnect => "A connection dropped",
        MatchEndReason.Timeout => "Ended after a long pause",
        MatchEndReason.NeverConnected => "The link never connected",
        MatchEndReason.Moderated => "Ended by a moderator",
        _ => "Ended by a server problem",
    };

    // ------------------------------------------------------------------ prompts

    public MenuScreen CreateChallengeScreen(ChallengeDto challenge)
    {
        string game = challenge.FromGame?.Title is { Length: > 0 } title ? $" (playing {title})" : "";
        return new LiveMenuScreen("Link challenge", () => client.Version, items =>
        {
            items.Add(new MenuItem
            {
                Label = "Accept",
                Hint = "Connect your link cables",
                Activate = () => client.RespondToChallenge(challenge, accept: true),
            });
            items.Add(new MenuItem
            {
                Label = "Decline",
                Activate = () =>
                {
                    client.RespondToChallenge(challenge, accept: false);
                    menu.Pop();
                },
            });
        })
        {
            Status = () => $"{challenge.From.DisplayName} wants to link{game}",
            CloseWhen = () => client.IncomingChallenges.All(c => c.ChallengeId != challenge.ChallengeId),
        };
    }

    public MenuScreen CreateRoomInviteScreen(RoomInviteDto invite)
    {
        var screen = new MenuScreen("Room invite") { Status = () => $"{invite.From.DisplayName} invited you to {invite.RoomName}" };
        screen.Items.Add(new MenuItem
        {
            Label = "Join",
            Activate = () =>
            {
                menu.Pop();
                JoinRoom(invite.InviteCode, null);
            },
        });
        screen.Items.Add(new MenuItem { Label = "Ignore", Activate = menu.Pop });
        return screen;
    }
}
