using System.Globalization;
using AcidBoy.Desktop.Ui;
using AcidBoy.Online;

namespace AcidBoy.Desktop.Online;

/// <summary>
/// The "Online" menu screens: sign-in, channels, private rooms, friends and match history. <paramref name="gameProblem"/>
/// says why the running game can't link with another player's game (a Game Boy Advance game needs the same game), or
/// null when it can.
/// </summary>
internal sealed class OnlineMenus(OnlineClient client, MenuSystem menu, Settings settings, bool serverOverridden, Action<string> showMessage,
    Action openChat, Func<string?> currentLink, Action unplug, Func<GameInfo?, string?>? gameProblem = null)
{
    private string? GameProblem(GameInfo? theirs) => gameProblem?.Invoke(theirs);

    /// <summary>The game a player shows in the current lobby, or null (not in it, or no game).</summary>
    private GameInfo? GameOf(Guid player) => client.Members.FirstOrDefault(m => m.AccountId == player)?.Game;

    private Guid? Me => client.Account?.Id;

    public MenuScreen CreateRoot() => new LiveMenuScreen("Online", () => client.Version, BuildRoot)
    {
        Status = RootStatus,
        Shown = () =>
        {
            if (client.Server is not null && client.State is OnlineState.SignedOut or OnlineState.Offline && client.Providers.Count == 0)
                client.LoadProviders();
        },
        Closing = () => settings.Save(),
    };

    /// <summary>The server's own name when known, else its address.</summary>
    private string ServerName => client.Info?.Name is { Length: > 0 } name ? name : client.Server?.Authority ?? "";

    private string RootStatus() => client.Server is null ? "Add a server to play online" : client.State switch
    {
        OnlineState.SignedOut => client.LastError ?? $"Not signed in  ({ServerName})",
        OnlineState.SigningIn => "Signing in...",
        OnlineState.Connecting => $"Connecting to {ServerName}...",
        OnlineState.Online => $"Online as {client.Account?.DisplayName}  ({ServerName})",
        OnlineState.Offline => client.LastError ?? "Offline",
        _ => "",
    };

    private void BuildRoot(List<MenuItem> items)
    {
        if (client.Server is null)
        {
            items.Add(new MenuItem
            {
                Label = "Add a server...",
                Hint = "The address of an AcidBoy Online server: a friend's, a community's or your own",
                Activate = () => menu.Push(CreateAddServerScreen()),
            });
            return;
        }
        if (client.Info?.Motd is { Length: > 0 } motd)
            items.Add(new MenuItem { Label = motd, Hint = $"Message from {ServerName}", Enabled = () => false });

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
                        Label = p.Id == AuthProviders.Password ? "Username and password..." : $"Sign in with {p.Name}",
                        Hint = p.Id switch
                        {
                            AuthProviders.Dev => "Development servers only: just pick a name",
                            AuthProviders.Password => client.Info?.PasswordRegistration == true
                                ? "Sign in, or create an account on this server"
                                : "Sign in with the account this server's staff gave you",
                            _ => "Opens your web browser",
                        },
                        Activate = () =>
                        {
                            if (p.Id == AuthProviders.Password)
                                menu.Push(CreatePasswordScreen());
                            else if (p.Id == AuthProviders.Dev)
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
                items.Add(ServersItem());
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
        if (client.Info?.PasswordSignIn == true)
            items.Add(new MenuItem
            {
                Label = "Change password...",
                Hint = "For accounts with a username and password on this server",
                Activate = () => menu.Push(CreateChangePasswordScreen()),
            });
        items.Add(ServersItem());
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

    // ------------------------------------------------------------------ servers

    private MenuItem ServersItem() => new()
    {
        Label = "Servers...",
        Value = () => ServerName,
        Hint = serverOverridden ? "Chosen with --server for this run" : "Switch servers or add one; each keeps its own sign-in",
        Enabled = () => !serverOverridden,
        Activate = () => menu.Push(CreateServersScreen()),
    };

    private MenuScreen CreateServersScreen() => new LiveMenuScreen("Servers", () => client.Version + settings.OnlineServers.Count, items =>
    {
        foreach (var server in settings.OnlineServers)
        {
            var s = server;
            var uri = new Uri(s.Url);
            bool current = client.Server == uri;
            items.Add(new MenuItem
            {
                Label = s.Name is { Length: > 0 } name ? name : uri.Authority,
                Value = () => current ? "In use" : s.RefreshToken is not null ? "Signed in" : "",
                Hint = uri.AbsoluteUri,
                Activate = () => menu.Push(CreateServerScreen(s)),
            });
        }
        items.Add(new MenuItem
        {
            Label = "Add a server...",
            Hint = "The address of an AcidBoy Online server: a friend's, a community's or your own",
            Activate = () => menu.Push(CreateAddServerScreen()),
        });
    })
    {
        Status = () => "Anyone can run an AcidBoy Online server; add the ones you play on",
        Closing = () => settings.Save(),
    };

    private MenuScreen CreateServerScreen(SavedServer server)
    {
        var uri = new Uri(server.Url);
        var screen = new MenuScreen(server.Name ?? uri.Authority) { Status = () => uri.AbsoluteUri };
        screen.Items.Add(new MenuItem
        {
            Label = "Use this server",
            Enabled = () => client.Server != uri,
            Activate = () =>
            {
                SwitchTo(server);
                menu.Pop();
            },
        });
        screen.Items.Add(new MenuItem
        {
            Label = "Sign out",
            Hint = "Forget this server's sign-in",
            Enabled = () => server.RefreshToken is not null || (client.Server == uri && client.Account is not null),
            Activate = () =>
            {
                if (client.Server == uri)
                {
                    client.SignOut();
                    client.LoadProviders();
                }
                server.RefreshToken = null; // not the current server: forgetting it is all we can do
                settings.Save();
                showMessage($"Signed out of {screen.Title}");
            },
        });
        screen.Items.Add(new MenuItem
        {
            Label = "Remove",
            Hint = "Remove the server and its sign-in from this list",
            Activate = () =>
            {
                if (client.Server == uri) client.SignOut();
                settings.RemoveServer(uri);
                if (client.Server == uri)
                {
                    if (settings.CurrentServer is { } next) SwitchTo(next);
                    else client.SetServer(null);
                }
                settings.Save();
                showMessage($"Removed {screen.Title}");
                menu.Pop();
            },
        });
        return screen;
    }

    /// <summary>Makes a saved server the current one, signing in with its saved sign-in if it has one.</summary>
    private void SwitchTo(SavedServer server)
    {
        settings.OnlineCurrentServer = server.Url;
        settings.Save();
        client.SetServer(new Uri(server.Url), SecretProtector.Unprotect(server.RefreshToken));
    }

    /// <summary>Asks for an address, checks that an AcidBoy server of a compatible version answers there, then adds it.</summary>
    private MenuScreen CreateAddServerScreen() => new TextInputScreen("Add a server", "Address", "",
        "e.g. acidboy.example.com or https://play.example.org", text =>
        {
            if (Settings.ParseServerUrl(text) is not { } uri) return "Enter a server address";
            menu.Pop();
            menu.Push(CreateProbeScreen(uri));
            return "";
        }, maxLength: 200);

    private MenuScreen CreateProbeScreen(Uri uri)
    {
        ServerInfoDto? info = null;
        string? error = null;
        bool done = false;
        int version = 0;
        client.Probe(uri, (result, problem) =>
        {
            (info, error, done) = (result, problem, true);
            version++;
        });
        return new LiveMenuScreen("Add a server", () => version, items =>
        {
            if (!done)
            {
                items.Add(new MenuItem { Label = "Cancel", Activate = menu.Pop });
                return;
            }
            if (info is not null)
            {
                items.Add(new MenuItem
                {
                    Label = $"Add {info.Name}",
                    Hint = info.Motd ?? $"AcidBoy server {info.ServerVersion}",
                    Activate = () =>
                    {
                        var entry = settings.AddServer(uri, info.Name);
                        SwitchTo(entry);
                        menu.Pop();
                        showMessage($"Added {info.Name}");
                    },
                });
            }
            items.Add(new MenuItem { Label = "Back", Activate = menu.Pop });
        })
        {
            Status = () => !done ? $"Checking {uri.Authority}..."
                : error ?? $"{info!.Name}  ·  {uri.AbsoluteUri}",
        };
    }

    // ------------------------------------------------------------------ passwords

    private MenuScreen CreatePasswordScreen()
    {
        var screen = new MenuScreen("Username and password") { Status = () => ServerName };
        screen.Items.Add(new MenuItem { Label = "Sign in...", Activate = () => AskCredentials(create: false) });
        if (client.Info?.PasswordRegistration == true)
            screen.Items.Add(new MenuItem
            {
                Label = "Create an account...",
                Hint = "A new account on this server, with a username and password",
                Activate = () => AskCredentials(create: true),
            });
        return screen;
    }

    private string PasswordHint(string normal) =>
        client.Server is { } server && OnlineClient.IsInsecure(server)
            ? "Warning: this server doesn't use https; the password is sent unencrypted"
            : normal;

    /// <summary>Username, then password (twice for a new account), then signs in or creates the account.</summary>
    private void AskCredentials(bool create)
    {
        menu.Push(new TextInputScreen(create ? "Create an account" : "Sign in", "Username", "",
            create ? "3-24 letters, digits, '.', '-' or '_'" : "Your username on this server", userName =>
            {
                if (userName.Length < 3) return "At least 3 characters";
                menu.Pop();
                menu.Push(new TextInputScreen(create ? "Create an account" : "Sign in", "Password", "",
                    PasswordHint(create ? "At least 8 characters" : $"For {userName}"), password =>
                    {
                        if (!create)
                        {
                            client.SignInPassword(userName, password);
                            menu.Pop(); // this screen; returning null then closes the sign-in choice too
                            return null;
                        }
                        if (password.Length < 8) return "At least 8 characters";
                        menu.Pop();
                        menu.Push(new TextInputScreen("Create an account", "Repeat password", "", "Type the password again", repeat =>
                        {
                            if (repeat != password) return "The passwords don't match";
                            client.Register(userName, password);
                            menu.Pop();
                            return null;
                        }, maxLength: 128, mask: true));
                        return "";
                    }, maxLength: 128, mask: true));
                return "";
            }, maxLength: 24));
    }

    private MenuScreen CreateChangePasswordScreen() => new TextInputScreen("Change password", "Current password", "",
        PasswordHint("Your password now"), current =>
        {
            menu.Pop();
            menu.Push(new TextInputScreen("Change password", "New password", "", PasswordHint("At least 8 characters"), replacement =>
            {
                if (replacement.Length < 8) return "At least 8 characters";
                client.ChangePassword(current, replacement, error => showMessage(error ?? "Password changed"));
                return null; // closes this screen, back to the Online menu
            }, maxLength: 128, mask: true));
            return "";
        }, maxLength: 128, mask: true);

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
            string? problem = GameProblem(GameOf(player.Id));
            items.Add(new MenuItem
            {
                Label = "Challenge to link",
                Hint = problem ?? (currentLink() is null ? "Ask to connect your link cables (for trades, battles, versus games)"
                    : "Unplug your current link first (Online > Unplug link cable)"),
                Enabled = () => client.IsOnline && status != PresenceStatus.InMatch && client.OutgoingChallenge is null && currentLink() is null
                    && problem is null,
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
        })
        {
            // A turned-off item can't be selected, so its hint never shows: the reason goes under the title.
            Status = () => GameProblem(GameOf(player.Id)) is { } problem ? $"Can't challenge: {problem}" : null,
        };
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
                Hint = GameProblem(challenge.FromGame) ?? "Connect your link cables",
                Enabled = () => GameProblem(challenge.FromGame) is null,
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
            Status = () => GameProblem(challenge.FromGame) is { } problem
                ? $"{challenge.From.DisplayName} wants to link{game}. {problem}"
                : $"{challenge.From.DisplayName} wants to link{game}",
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
