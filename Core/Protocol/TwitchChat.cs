#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ChatAvi
{
    internal interface ITwitchSignInStore
    {
        Task<IDisposable> Lock(CancellationToken stop);
        (string Access, string Refresh)? Load();
        void Save(string access, string refresh);
        void Clear();
    }

    internal sealed class HypeTrainStatus
    {
        public readonly int Level;
        public readonly double Progress;
        public readonly DateTimeOffset ExpiresAt;
        public HypeTrainStatus(int level, double progress, DateTimeOffset expiresAt)
        {
            Level = level;
            Progress = Math.Max(0, Math.Min(1, progress));
            ExpiresAt = expiresAt;
        }
    }

    internal sealed class TwitchChat
    {
        // Shared public application ID for the relay and Unity tester.
        internal const string AppClientId = "mtbl2hmth64ptxxeax1ovjdgj8upaw";
        private const string Identity = "https://id.twitch.tv/oauth2/";
        private const string Helix = "https://api.twitch.tv/helix/";
        private const string Scope = "user:read:chat";
        private const string FollowsScope = "user:read:follows";
        internal bool RequestLiveFollows { get; set; }
        internal string? AccountLogin { get; private set; }
        private bool canReadFollows;
        internal bool CanReadFollows => canReadFollows;
        private const string TrainScope = "channel:read:hype_train", TrainPrefix = "channel.hype_train.";
        internal Action<HypeTrainStatus?>? OnHypeTrain { get; set; }
        private const string PollScope = "channel:read:polls", PollPrefix = "channel.poll.";
        internal Action<TwitchPoll?>? OnPoll { get; set; }
        private PollEvents polls = new();
        private bool canReadPolls, pollUnavailable;
        private bool NeedsGrant => (OnHypeTrain != null && !canReadTrain) || (OnPoll != null && !canReadPolls);
        private string RequestedScopes => Scope + (RequestLiveFollows || canReadFollows ? " " + FollowsScope : "")
            + (OnHypeTrain != null || canReadTrain ? " " + TrainScope : "")
            + (OnPoll != null || canReadPolls ? " " + PollScope : "");
        private bool canReadTrain, trainEnded;
        private string trainId = "";
        private DateTimeOffset trainStarted, trainWatermark;
        private const string Post = "channel.chat.message", Delete = "channel.chat.message_delete";
        private const string ClearUser = "channel.chat.clear_user_messages", ClearRoom = "channel.chat.clear";
        private static readonly string[] SubscriptionTypes = { Delete, ClearUser, ClearRoom, Post, TwitchSupport.Notice };
        internal bool SubscriptionAlerts { get; set; } = true;
        private const int SubscriptionsPerSocket = 300;
        public static int MaxChatRooms => SubscriptionsPerSocket / (SubscriptionTypes.Length - 1);
        internal static int MaxRoomsWithAlerts => SubscriptionsPerSocket / SubscriptionTypes.Length;
        private int LinksPerRoom => SubscriptionTypes.Length - (SubscriptionAlerts ? 0 : 1);
        private static readonly Uri Events = new("wss://eventsub.wss.twitch.tv/ws?keepalive_timeout_seconds=30");
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
        private readonly HashSet<string> _seen = new();
        private readonly Queue<string> _recent = new();
        private string _token = "", _refresh = "", _user = "", _broadcaster = "";
        private DateTimeOffset _expires, _nextCheck;
        private sealed class ChatRoom
        {
            public string BroadcasterId = "";
            public string? ProfileUrl;
            public DateTimeOffset ClearedThrough;
            public readonly HashSet<string> Deleted = new();
            public readonly Dictionary<string, DateTimeOffset> UserClears = new();
        }
        private readonly Dictionary<string, ChatRoom> rooms = new(StringComparer.OrdinalIgnoreCase);
        // A removed dictionary slot can be reused by an addition. Keep the user's
        // visible order explicit so polls and Hype Trains always follow row one.
        private readonly List<string> roomOrder = new();
        private string FirstRoom => roomOrder[0];
        private readonly System.Diagnostics.Stopwatch joinClock = System.Diagnostics.Stopwatch.StartNew();
        private readonly Queue<TimeSpan> recentJoins = new();
        private sealed class JoiningRoom
        {
            public readonly string Login;
            public readonly Queue<(JObject Frame, Action<ChatMessage> Message, Action<ChatRemoval> Moderate)> Notifications = new();
            public JoiningRoom(string login) => Login = login;
        }
        private JoiningRoom? pendingRoom;
        internal RoomSubscriptions? ConnectedRooms { get; private set; }
        internal string Selection => rooms.Count <= 3 ? "#" + string.Join(rooms.Count == 2 ? " and #" : ", #", roomOrder) : rooms.Count + " Twitch channels";
        internal int RoomLimit
        {
            get
            {
                int reserved = _user == _broadcaster ?
                    (OnPoll != null && canReadPolls ? 3 : 0) + (OnHypeTrain != null && canReadTrain ? 3 : 0) : 0;
                return (SubscriptionsPerSocket - reserved) / LinksPerRoom;
            }
        }

        private readonly string clientId;
        private readonly ChatArtwork artwork;
        private readonly ChatBotFilter bots;
        private readonly ITwitchSignInStore? signInStore;
        private readonly HttpClient http;

        public TwitchChat(string clientId, string channel, ChatArtwork artwork, ChatBotFilter bots,
            ITwitchSignInStore? signInStore = null, HttpClient? http = null, IEnumerable<string>? additionalChannels = null)
            : this(clientId, (additionalChannels ?? Array.Empty<string>()).Prepend(channel), artwork, bots, signInStore, http) { }

        public TwitchChat(string clientId, IEnumerable<string> channels, ChatArtwork artwork, ChatBotFilter bots,
            ITwitchSignInStore? signInStore = null, HttpClient? http = null)
        {
            this.clientId = clientId;
            foreach (string value in channels)
            {
                string login = NormalizeChannel(value);
                if (login.Length == 0 || rooms.ContainsKey(login)) continue;
                rooms.Add(login, new ChatRoom());
                roomOrder.Add(login);
            }
            this.artwork = artwork;
            this.bots = bots;
            this.signInStore = signInStore;
            this.http = http ?? Http;
        }

        public static string NormalizeChannel(string name) => name.Trim().TrimStart('#').ToLowerInvariant();
        public static bool ValidChannel(string name) => Regex.IsMatch(name, @"\A[a-z0-9_]{1,25}\z");

        private static void ResolveRoom(JArray users, string login, ChatRoom room)
        {
            var user = users.FirstOrDefault(u => string.Equals(u.Value<string>("login"), login, StringComparison.OrdinalIgnoreCase));
            room.BroadcasterId = user?.Value<string>("id") ?? throw new InvalidOperationException("Twitch channel #" + login + " was not found.");
            room.ProfileUrl = user!.Value<string>("profile_image_url");
        }

        public async Task Run(Action<Uri, string> authorize, Action<string> status,
            Action<ChatMessage> message, Action<ChatRemoval> moderate, CancellationToken stop)
        {
            if (rooms.Count == 0) throw new InvalidOperationException("Add a channel to read Twitch chat.");
            if (rooms.Count > SubscriptionsPerSocket / LinksPerRoom)
                throw new InvalidOperationException(SubscriptionAlerts ?
                    "Choose up to 60 chats with subscription alerts, or turn off subscription alerts for up to 75 chats." :
                    $"Select up to {MaxChatRooms} chat channels per relay connection.");
            await EnsureSignIn(authorize, stop);
            var users = await GetUsers(rooms.Keys, stop);
            foreach (var item in rooms) ResolveRoom(users, item.Key, item.Value);
            _broadcaster = rooms[FirstRoom].BroadcasterId;
            if (_user == _broadcaster && NeedsGrant)
            {
                // Upgrade an existing broadcaster's chat-only grant once. Viewer logins stay usable.
                using var lease = signInStore == null ? null : await signInStore.Lock(stop);
                if (signInStore?.Load() is { } saved) (_token, _refresh) = saved;
                if (!await CheckIdentity(stop) || NeedsGrant)
                {
                    await SignIn(authorize, stop);
                }
            }
            int failures = 0;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    await MaintainToken(stop);
                    status("Joining " + Selection + "…");
                    await Listen(detail => { failures = 0; status("Listening to " + Selection + detail); }, message, moderate, stop);
                }
                catch (Exception ex) when (!stop.IsCancellationRequested && IsTransient(ex))
                {
                    // A fresh subscription cannot replay deletions missed during the outage.
                    if (failures == 0) { OnHypeTrain?.Invoke(null); OnPoll?.Invoke(null); moderate(ChatRemoval.Room); }
                    int seconds = Math.Min(30, 2 << Math.Min(failures++, 4));
                    status($"Twitch connection interrupted. Retrying in {seconds}s.");
                    await Task.Delay(TimeSpan.FromSeconds(seconds), stop);
                }
            }
        }

        internal static bool IsTransient(Exception ex) => ex switch
        {
            TwitchHttpException http => http.Status == HttpStatusCode.TooManyRequests || (int)http.Status >= 500,
            WebSocketException or IOException or OperationCanceledException or HttpRequestException => true,
            _ => false
        };

        // A null result means the picker needs an interactive grant. An empty list means no follows are live.
        internal async Task<string[]?> GetLiveFollows(Action<Uri, string>? authorize, CancellationToken stop)
        {
            RequestLiveFollows = true;
            if (ConnectedRooms != null)
            {
                // Only use the live chat's current account while its socket is open.
                if (!canReadFollows) return null;
            }
            else if (!await EnsureSignIn(authorize, stop, requireFollows: true)) return null;
            var logins = new HashSet<string>(StringComparer.Ordinal);
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            string path = "streams/followed?first=100&user_id=" + Uri.EscapeDataString(_user);
            string? cursor = null;
            do
            {
                var page = await Api(HttpMethod.Get, path + (cursor == null ? "" : "&after=" + Uri.EscapeDataString(cursor)), null, stop);
                if (page["data"] is not JArray streams) throw new InvalidDataException("Twitch returned an invalid list of live follows.");
                foreach (var stream in streams)
                {
                    string login = NormalizeChannel(stream.Value<string>("user_login") ?? "");
                    if (ValidChannel(login)) logins.Add(login);
                }
                cursor = page["pagination"]?.Value<string>("cursor");
            } while (!string.IsNullOrEmpty(cursor) && cursors.Add(cursor!));
            return logins.OrderBy(login => login, StringComparer.Ordinal).ToArray();
        }

        internal Task SignInForDiscovery(Action<Uri, string> authorize, CancellationToken stop) =>
            EnsureSignIn(authorize, stop);

        internal async Task<HashSet<string>> GetLiveChannels(IEnumerable<string> channels, CancellationToken stop)
        {
            var names = channels.Select(NormalizeChannel).Where(ValidChannel).Distinct(StringComparer.Ordinal).ToArray();
            var live = new HashSet<string>(StringComparer.Ordinal);
            if (names.Length == 0) return live; // An unfiltered streams request returns unrelated broadcasters.
            if (ConnectedRooms == null) await MaintainToken(stop);
            for (int i = 0; i < names.Length; i += 100)
            {
                var batch = names.Skip(i).Take(100).ToArray();
                string path = "streams?first=100" + string.Concat(batch.Select(login => "&user_login=" + login));
                var response = await Api(HttpMethod.Get, path, null, stop);
                if (response["data"] is not JArray streams) throw new InvalidDataException("Invalid Twitch stream list.");
                foreach (var stream in streams)
                {
                    string login = NormalizeChannel(stream.Value<string>("user_login") ?? "");
                    if (batch.Contains(login) && stream.Value<string>("type") == "live") live.Add(login);
                }
            }
            return live;
        }

        private async Task<JArray> GetUsers(IEnumerable<string> logins, CancellationToken stop)
        {
            string query = string.Join("&", logins.Select(login => "login=" + Uri.EscapeDataString(login)));
            var response = await Api(HttpMethod.Get, "users?" + query, null, stop);
            return response["data"] as JArray ?? throw new InvalidDataException("Twitch returned an invalid list of users.");
        }

        internal async Task LoadProfilePictures(IEnumerable<string> logins, Action<string, Uri?> receive, CancellationToken stop)
        {
            var names = logins.Select(NormalizeChannel).Where(ValidChannel).Distinct(StringComparer.Ordinal).ToArray();
            for (int i = 0; i < names.Length; i += 100)
            {
                var batch = names.Skip(i).Take(100).ToArray();
                var users = await GetUsers(batch, stop);
                stop.ThrowIfCancellationRequested();
                var pictures = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase);
                foreach (var user in users)
                {
                    if (user.Value<string>("login") is string login &&
                        Uri.TryCreate(user.Value<string>("profile_image_url"), UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps)
                        pictures[login] = url;
                }
                foreach (string login in batch)
                    receive(login, pictures.TryGetValue(login, out var url) ? url : null);
            }
        }

        private async Task<bool> EnsureSignIn(Action<Uri, string>? authorize, CancellationToken stop, bool requireFollows = false)
        {
            // Device-flow refresh tokens can only be used once. Read and rotate under one lock
            // so two relay windows can safely share a login across different channels.
            using var lease = signInStore == null ? null : await signInStore.Lock(stop);
            if (signInStore != null) (_token, _refresh) = signInStore.Load() ?? ("", "");
            bool valid = false;
            if (_token.Length > 0)
            {
                try
                {
                    valid = await CheckIdentity(stop) && DateTimeOffset.UtcNow.AddMinutes(2) < _expires;
                    if (!valid)
                    {
                        SetTokens(await Form("token", new()
                        {
                            ["client_id"] = clientId, ["grant_type"] = "refresh_token", ["refresh_token"] = _refresh
                        }, stop));
                        valid = await CheckIdentity(stop);
                    }
                }
                catch (TwitchHttpException ex) when (ex.InvalidRefreshToken) { }
                catch (MissingChatPermissionException) { }
                if (valid && (!requireFollows || canReadFollows)) return true;
                if (!valid) signInStore?.Clear();
            }
            if (!valid) AccountLogin = null;
            if (authorize == null)
            {
                if (requireFollows) return false;
                throw new InvalidOperationException("Twitch sign-in expired. Connect again to authorize chat.");
            }
            if (!valid) _user = "";
            await SignIn(authorize, stop, requireFollows);
            return true;
        }

        private async Task SignIn(Action<Uri, string> authorize, CancellationToken stop, bool requireFollows = false)
        {
            var device = await Form("device", new() { ["client_id"] = clientId, ["scopes"] = RequestedScopes }, stop);
            var uri = new Uri(device.Value<string>("verification_uri")!);
            authorize(uri, device.Value<string>("user_code")!);
            var end = DateTimeOffset.UtcNow.AddSeconds(device.Value<int>("expires_in"));
            int interval = Math.Max(1, device.Value<int>("interval"));
            var fields = new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["scopes"] = RequestedScopes,
                ["device_code"] = device.Value<string>("device_code")!,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
            };
            while (DateTimeOffset.UtcNow < end)
            {
                await Task.Delay(TimeSpan.FromSeconds(interval), stop);
                try { SetTokens(await Form("token", fields, stop), persist: false); }
                catch (HttpRequestException ex) when (ex.Message.IndexOf("authorization_pending", StringComparison.OrdinalIgnoreCase) >= 0) { continue; }
                catch (HttpRequestException ex) when (ex.Message.IndexOf("slow_down", StringComparison.OrdinalIgnoreCase) >= 0) { interval += 5; continue; }
                if (!await CheckIdentity(stop)) throw new InvalidOperationException("Twitch rejected the new sign-in.");
                if (requireFollows && !canReadFollows) throw new InvalidOperationException("Twitch did not grant permission to read follows.");
                signInStore?.Save(_token, _refresh);
                return;
            }
            throw new InvalidOperationException("The Twitch sign-in code expired. Connect again for a new code.");
        }

        private void SetTokens(JObject data, bool persist = true)
        {
            string? access = data.Value<string>("access_token"), refresh = data.Value<string>("refresh_token");
            if (string.IsNullOrEmpty(access) || string.IsNullOrEmpty(refresh))
                throw new InvalidOperationException("Twitch returned an incomplete sign-in.");
            _token = access!;
            _refresh = refresh!;
            // Persist the replacement immediately, even if the following validation is interrupted.
            if (persist) signInStore?.Save(_token, _refresh);
        }

        private async Task<bool> CheckIdentity(CancellationToken stop)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Identity + "validate");
            request.Headers.Authorization = new AuthenticationHeaderValue("OAuth", _token);
            JObject identity;
            try { identity = await Send(request, stop); }
            catch (TwitchHttpException ex) when (ex.Status == HttpStatusCode.Unauthorized) { return false; }
            string? user = identity.Value<string>("user_id");
            if (identity.Value<string>("client_id") != clientId || string.IsNullOrEmpty(user) ||
                identity["scopes"] is not JArray scopes || !scopes.Values<string>().Contains(Scope))
                throw new MissingChatPermissionException();
            if (_user.Length > 0 && _user != user)
                throw new InvalidOperationException("The saved Twitch account changed. Connect again to use it.");
            _user = user!;
            AccountLogin = identity.Value<string>("login");
            canReadFollows = scopes.Values<string>().Contains(FollowsScope);
            canReadTrain = scopes.Values<string>().Contains(TrainScope);
            canReadPolls = scopes.Values<string>().Any(s => s == PollScope || s == "channel:manage:polls");
            _expires = DateTimeOffset.UtcNow.AddSeconds(identity.Value<int>("expires_in"));
            _nextCheck = DateTimeOffset.UtcNow.AddMinutes(55);
            return true;
        }

        private Task MaintainToken(CancellationToken stop) =>
            DateTimeOffset.UtcNow.AddMinutes(2) >= _expires || DateTimeOffset.UtcNow >= _nextCheck
                ? EnsureSignIn(null, stop) : Task.CompletedTask;

        // The socket reader and the UI both run on the caller's synchronization context.
        // Live changes use the current socket lifetime and never restart the reader.
        internal sealed class RoomSubscriptions
        {
            private readonly TwitchChat chat;
            private readonly CancellationToken stop;
            private sealed class RoomLinks
            {
                public string Messages = "";
                public readonly List<string> Other = new();
            }
            private readonly Dictionary<string, RoomLinks> links = new();
            private bool removing;
            internal string SessionId;
            internal string EventStatus { get; set; } = "";

            internal RoomSubscriptions(TwitchChat chat, string sessionId, CancellationToken stop)
            {
                this.chat = chat;
                SessionId = sessionId;
                this.stop = stop;
            }

            internal async Task SubscribeExisting()
            {
                foreach (string login in chat.roomOrder)
                    await Subscribe(login, chat.rooms[login], links[login] = new RoomLinks());
            }

            private static string SubscriptionId(JObject response) =>
                response["data"]?.First?.Value<string>("id") ?? throw new InvalidDataException("Twitch did not return a subscription ID.");

            internal async Task SubscribeEvent(string type, string version)
            {
                var room = links[chat.FirstRoom];
                var result = await chat.Api(HttpMethod.Post, "eventsub/subscriptions", new {
                    type, version, condition = new { broadcaster_user_id = chat._broadcaster },
                    transport = new { method = "websocket", session_id = SessionId }
                }, stop);
                room.Other.Add(SubscriptionId(result));
            }

            private async Task Unsubscribe(string id, CancellationToken token)
            {
                try { await chat.Api(HttpMethod.Delete, "eventsub/subscriptions?id=" + Uri.EscapeDataString(id), null, token); }
                catch (TwitchHttpException ex) when (ex.Status == HttpStatusCode.NotFound) { }
            }

            // After a partial join or a successful leave, reclaim any moderation and
            // event subscriptions. Keep failed IDs for a retry before rejoining.
            private async Task ReleaseOther(string login)
            {
                var room = links[login];
                using var cleanup = CancellationTokenSource.CreateLinkedTokenSource(stop);
                cleanup.CancelAfter(TimeSpan.FromSeconds(5));
                foreach (string id in room.Other.ToArray())
                {
                    if (cleanup.IsCancellationRequested) break;
                    try
                    {
                        await Unsubscribe(id, cleanup.Token);
                        room.Other.Remove(id);
                    }
                    catch (Exception ex) when (IsTransient(ex) || ex is TwitchHttpException or JsonException) { }
                }
                if (room.Other.Count == 0) links.Remove(login);
            }

            internal async Task RemoveChannel(string name, Action removed)
            {
                stop.ThrowIfCancellationRequested();
                string login = NormalizeChannel(name);
                if (removing || chat.pendingRoom != null) throw new InvalidOperationException("Another channel change is in progress.");
                if (!chat.rooms.ContainsKey(login)) throw new InvalidOperationException($"#{login} is not connected.");
                if (chat.rooms.Count == 1) throw new InvalidOperationException("Disconnect to close the last channel.");
                removing = true;
                try
                {
                    // Stop messages first. A rejected request leaves moderation and
                    // the visible group intact, so the user can safely retry.
                    await Unsubscribe(links[login].Messages, stop);
                    stop.ThrowIfCancellationRequested();
                    bool first = chat.FirstRoom == login;
                    chat.rooms.Remove(login);
                    chat.roomOrder.Remove(login);
                    if (first)
                    {
                        chat._broadcaster = chat.rooms[chat.FirstRoom].BroadcasterId;
                        chat.OnHypeTrain?.Invoke(null);
                        chat.OnPoll?.Invoke(null);
                    }
                    removed();
                    await ReleaseOther(login);
                    if (first || (chat.rooms.Count == chat.RoomLimit && eventsDeferred))
                    {
                        stop.ThrowIfCancellationRequested();
                        try { await RefreshEvents(); }
                        catch (Exception ex) when (!stop.IsCancellationRequested && (IsTransient(ex) || ex is TwitchHttpException or JsonException))
                        {
                            EventStatus = " · Chat is connected. Couldn’t start channel events. " + ex.Message;
                        }
                    }
                }
                finally { removing = false; }
            }

            private bool eventsDeferred;
            internal async Task RefreshEvents()
            {
                eventsDeferred = chat.rooms.Count > chat.RoomLimit;
                EventStatus = eventsDeferred ? $" · Remove a channel to enable events for #{chat.FirstRoom}."
                    : await chat.SubscribeHeaders(this, stop);
            }

            internal async Task<string?> AddChannel(string name)
            {
                stop.ThrowIfCancellationRequested();
                string login = NormalizeChannel(name);
                if (!ValidChannel(login)) throw new ArgumentException("Enter a Twitch channel login.");
                if (removing || chat.pendingRoom != null) throw new InvalidOperationException("Another channel change is in progress.");
                if (chat.rooms.ContainsKey(login)) throw new InvalidOperationException($"#{login} is already selected.");
                if (chat.rooms.Count >= chat.RoomLimit)
                    throw new InvalidOperationException($"This connection supports up to {chat.RoomLimit} chat channels.");
                var room = new ChatRoom();
                var pending = chat.pendingRoom = new JoiningRoom(login);
                try
                {
                    if (links.ContainsKey(login))
                    {
                        await ReleaseOther(login);
                        stop.ThrowIfCancellationRequested();
                        if (links.ContainsKey(login)) throw new InvalidOperationException("Twitch is still releasing this channel. Try again shortly.");
                    }
                    ResolveRoom(await chat.GetUsers(new[] { login }, stop), login, room);
                    await Subscribe(login, room, links[login] = new RoomLinks());
                    stop.ThrowIfCancellationRequested();
                    // Only confirmed rooms influence Shared Chat deduplication and reconnects.
                    chat.rooms.Add(login, room);
                    chat.roomOrder.Add(login);
                }
                catch
                {
                    if (links.TryGetValue(login,out var partial))
                    {
                        // The optional notification subscription follows the chat join.
                        if (partial.Messages.Length>0) partial.Other.Add(partial.Messages);
                        partial.Messages="";
                        await ReleaseOther(login);
                    }
                    throw;
                }
                finally { chat.pendingRoom = null; }
                foreach (var item in pending.Notifications)
                    chat.Deliver(item.Frame, item.Message, item.Moderate);
                return room.ProfileUrl;
            }

            private async Task Subscribe(string login, ChatRoom room, RoomLinks created)
            {
                try
                {
                    // Share Twitch's rolling join limit across startup, additions and reconnects.
                    var recent = chat.recentJoins;
                    foreach (string type in SubscriptionTypes)
                    {
                        if (type == TwitchSupport.Notice && !chat.SubscriptionAlerts) continue;
                        if (type == Post && recent.Count == 20)
                        {
                            var remaining = recent.Peek() + TimeSpan.FromSeconds(10) - chat.joinClock.Elapsed;
                            if (remaining > TimeSpan.Zero) await Task.Delay(remaining, stop);
                            recent.Dequeue();
                        }
                        if (type == Post) recent.Enqueue(chat.joinClock.Elapsed);
                        var result = await chat.Api(HttpMethod.Post, "eventsub/subscriptions", new
                        {
                            type, version = "1",
                            condition = new { broadcaster_user_id = room.BroadcasterId, user_id = chat._user },
                            transport = new { method = "websocket", session_id = SessionId }
                        }, stop);
                        if (type == Post) created.Messages = SubscriptionId(result);
                        else created.Other.Add(SubscriptionId(result));
                    }
                }
                catch (TwitchHttpException ex) when (!IsTransient(ex) || ex.Status == HttpStatusCode.TooManyRequests)
                {
                    throw new InvalidOperationException("Cannot read chat for #" + login + ". " + ex.Message, ex);
                }
            }
        }

        private async Task<string> SubscribeHeaders(RoomSubscriptions subscriptions, CancellationToken stop)
        {
            string detail = "";
            trainId = "";
            trainEnded = false;
            trainStarted = trainWatermark = default;
            polls = new PollEvents();
            pollUnavailable = false;
            if (OnHypeTrain != null)
            {
                if (_user != _broadcaster) detail = " · Live Hype Trains require the broadcaster’s sign-in.";
                else if (!canReadTrain) detail = " · Hype Train permission was not granted.";
                else
                {
                    try
                    {
                        foreach (string phase in new[] { "begin", "progress", "end" })
                            await subscriptions.SubscribeEvent(TrainPrefix + phase, "2");
                        var since = DateTimeOffset.UtcNow;
                        var snapshot = await Api(HttpMethod.Get, "hypetrain/status?broadcaster_id=" + _broadcaster, null, stop);
                        stop.ThrowIfCancellationRequested();
                        if (trainWatermark <= since)
                        {
                            trainWatermark = since;
                            if (snapshot["data"]?.First?["current"] is JObject active) TrainEvent("progress", active, since);
                            else OnHypeTrain(null);
                        }
                    }
                    catch (TwitchHttpException ex) when (ex.Status == HttpStatusCode.Forbidden || ex.Status == HttpStatusCode.Unauthorized)
                    { detail = " · Hype Train access is unavailable for this channel."; }
                }
            }
            if (OnPoll != null)
            {
                if (_user != _broadcaster || !canReadPolls) detail += " · Live polls require the broadcaster’s poll permission.";
                else
                {
                    try
                    {
                        foreach (string phase in new[] { "begin", "progress", "end" })
                            await subscriptions.SubscribeEvent(PollPrefix + phase, "1");
                        var since = DateTimeOffset.UtcNow;
                        var snapshot = await Api(HttpMethod.Get, "polls?first=1&broadcaster_id=" + _broadcaster, null, stop);
                        stop.ThrowIfCancellationRequested();
                        if (snapshot["data"]?.First is JObject latest) polls.Apply("snapshot", latest, since, OnPoll);
                    }
                    catch (TwitchHttpException ex) when ((int)ex.Status >= 400 && (int)ex.Status < 500 && ex.Status != HttpStatusCode.TooManyRequests)
                    { pollUnavailable = true; OnPoll(null); detail += " · Poll access is unavailable for this channel."; }
                }
            }
            return detail;
        }

        private async Task Listen(Action<string> connected, Action<ChatMessage> message, Action<ChatRemoval> moderate, CancellationToken stop)
        {
            var session = await Open(Events, stop);
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var subscriptions = new RoomSubscriptions(this, session.Id, lifetime.Token);
            var joining = subscriptions.SubscribeExisting();
            var reader = new EventReader();
            var read = reader.Read(session.Socket, session.Timeout, lifetime.Token);
            try
            {
                // Earlier rooms can already send chat and ping frames while later rooms are joining.
                while (await Task.WhenAny(joining, read) != joining)
                {
                    var early = await read;
                    switch (Kind(early))
                    {
                        case "notification": Deliver(early, message, moderate); break;
                        case "session_reconnect": throw new IOException("Twitch moved the session while joining chat.");
                        case "revocation": throw new InvalidOperationException("Twitch revoked chat access while connecting.");
                    }
                    read = reader.Read(session.Socket, session.Timeout, lifetime.Token);
                }
                await joining;
                await subscriptions.RefreshEvents();
                ConnectedRooms = subscriptions;
                connected(subscriptions.EventStatus);
                while (true)
                {
                    var frame = await read;
                    switch (Kind(frame))
                    {
                        case "notification":
                            Deliver(frame, message, moderate);
                            break;
                        case "session_reconnect":
                            var url = new Uri(frame["payload"]!["session"]!.Value<string>("reconnect_url")!);
                            if (url.Scheme != "wss") throw new InvalidDataException("Invalid Twitch reconnect URL.");
                            var old = session;
                            session = await Open(url, stop);
                            subscriptions.SessionId = session.Id;
                            // Twitch transfers the subscription, then closes the old connection.
                            // Drain in-flight deliveries; the new socket buffers arrivals meanwhile.
                            using (old.Socket)
                            using (var drain = CancellationTokenSource.CreateLinkedTokenSource(stop))
                            {
                                drain.CancelAfter(TimeSpan.FromSeconds(2));
                                try
                                {
                                    while (true)
                                    {
                                        var pending = await reader.Read(old.Socket, old.Timeout, drain.Token);
                                        if (Kind(pending) == "notification") Deliver(pending, message, moderate);
                                    }
                                }
                                catch (Exception ex) when (!stop.IsCancellationRequested && IsTransient(ex)) { }
                            }
                            break;
                        case "revocation":
                            if (frame["payload"]!["subscription"]!["condition"]?.Value<string>("broadcaster_user_id") is string revoked &&
                                !rooms.Values.Any(room => room.BroadcasterId == revoked)) break;
                            string? reason = frame["payload"]!["subscription"]!.Value<string>("status");
                            if (frame["payload"]!["subscription"]!.Value<string>("type")?.StartsWith(PollPrefix, StringComparison.Ordinal) == true)
                            {
                                pollUnavailable = true;
                                OnPoll?.Invoke(null);
                                connected(subscriptions.EventStatus = " · Twitch revoked poll access.");
                                break;
                            }
                            if (frame["payload"]!["subscription"]!.Value<string>("type")?.StartsWith(TrainPrefix, StringComparison.Ordinal) == true)
                            {
                                OnHypeTrain?.Invoke(null);
                                connected(subscriptions.EventStatus = " · Twitch revoked Hype Train access.");
                                break;
                            }
                            throw new InvalidOperationException("Twitch ended the subscription (" + reason + "). Connect again.");
                    }
                    await MaintainToken(stop);
                    read = reader.Read(session.Socket, session.Timeout, lifetime.Token);
                }
            }
            finally
            {
                ConnectedRooms = null;
                lifetime.Cancel();
                session.Socket.Dispose();
                // Observe the sibling operation when cancellation or a failure interrupted setup.
                try { await Task.WhenAll(joining, read); } catch (Exception) { }
            }
        }

        private bool Remember(string key)
        {
            if (!_seen.Add(key)) return false;
            _recent.Enqueue(key);
            if (_recent.Count > 1024) _seen.Remove(_recent.Dequeue());
            return true;
        }

        internal Func<JToken,DateTimeOffset,bool,string?,ChatMessage>? FormatPost { get; set; }
        // The desktop relay can admit a post to its bounded queue before resolving artwork.
        internal Action<JToken,DateTimeOffset,bool,string?,string>? QueuePost { get; set; }

        private void TrainEvent(string phase, JToken data, DateTimeOffset stamp)
        {
            if (OnHypeTrain == null || phase != "begin" && phase != "progress" && phase != "end") return;
            string? id = data.Value<string>("id");
            if (string.IsNullOrEmpty(id) || !DateTimeOffset.TryParse(data.Value<string>("started_at"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var start)) return;
            bool end = phase == "end";
            if (start < trainStarted || (id == trainId && trainEnded) || (stamp < trainWatermark && !(end && id == trainId))) return;
            var status = default(HypeTrainStatus);
            if (!end)
            {
                if (!DateTimeOffset.TryParse(data.Value<string>("expires_at"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var expiry)) return;
                double goal = data.Value<double?>("goal") ?? 0;
                status = new HypeTrainStatus(data.Value<int?>("level") ?? 1, goal > 0 ? (data.Value<double?>("progress") ?? 0) / goal : 0, expiry);
            }
            trainId = id!; trainStarted = start; trainEnded = end;
            if (stamp > trainWatermark) trainWatermark = stamp;
            OnHypeTrain(status);
        }

        internal void Deliver(JObject frame, Action<ChatMessage> message, Action<ChatRemoval> moderate)
        {
            var payload = frame["payload"]!;
            var chat = payload["event"]!;
            string? type = payload["subscription"]!.Value<string>("type");
            string? postId = chat.Value<string>("message_id");
            var metadata = frame["metadata"];
            bool dated = DateTimeOffset.TryParse(metadata?.Value<string>("message_timestamp"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var timestamp);
            // Event notifications from the previous first room may be in flight.
            if ((type?.StartsWith(PollPrefix, StringComparison.Ordinal) == true || type?.StartsWith(TrainPrefix, StringComparison.Ordinal) == true) &&
                ((chat.Value<string>("broadcaster_user_id") is string broadcaster && _broadcaster.Length != 0 && broadcaster != _broadcaster) ||
                 (chat.Value<string>("broadcaster_user_login") is string owner && !string.Equals(owner, FirstRoom, StringComparison.OrdinalIgnoreCase)))) return;
            if (type?.StartsWith(PollPrefix, StringComparison.Ordinal) == true)
            {
                string? delivery = metadata?.Value<string>("message_id");
                if (!pollUnavailable && OnPoll != null && (delivery == null || Remember("poll/" + delivery)))
                    polls.Apply(type.Substring(PollPrefix.Length), chat, dated ? timestamp : DateTimeOffset.UtcNow, OnPoll);
                return;
            }
            if (type?.StartsWith(TrainPrefix, StringComparison.Ordinal) == true)
            {
                string? delivery = metadata?.Value<string>("message_id");
                if (delivery == null || Remember("train/" + delivery))
                    TrainEvent(type.Substring(TrainPrefix.Length), chat, dated ? timestamp : DateTimeOffset.UtcNow);
                return;
            }
            string login = chat.Value<string>("broadcaster_user_login")?.ToLowerInvariant() ?? (rooms.Count == 1 ? FirstRoom : "");
            if (!rooms.TryGetValue(login, out var room))
            {
                // WebSocket notifications can beat the HTTP response for the new room.
                // Preserve their order until the join succeeds, without delaying other chats.
                if (pendingRoom is { } pending && login == pending.Login)
                {
                    if (pending.Notifications.Count >= 64) pending.Notifications.Dequeue();
                    pending.Notifications.Enqueue((frame, message, moderate));
                }
                return;
            }
            string? label = rooms.Count > 1 ? login : null;
            if (type == Delete || type == ClearUser || type == ClearRoom)
            {
                string? deliveryId = metadata?.Value<string>("message_id");
                if (deliveryId != null && !Remember("moderation/" + deliveryId)) return;
                if (type == Delete)
                {
                    if (!string.IsNullOrEmpty(postId) && room.Deleted.Add(postId!)) moderate(ChatRemoval.Message(postId!, label));
                    return;
                }
                if (type == ClearUser)
                {
                    string? user = chat.Value<string>("target_user_id");
                    if (string.IsNullOrEmpty(user)) return;
                    if (dated)
                    {
                        if (room.UserClears.TryGetValue(user!, out var previous) && timestamp <= previous) return;
                        room.UserClears[user!] = timestamp;
                    }
                    moderate(ChatRemoval.User(user!, dated ? timestamp : DateTimeOffset.MaxValue, label));
                    return;
                }
                if (dated && timestamp <= room.ClearedThrough) return;
                if (dated) room.ClearedThrough = timestamp;
                moderate(label == null ? ChatRemoval.Room : ChatRemoval.ClearChannel(label, dated ? timestamp : DateTimeOffset.MaxValue));
                return;
            }
            bool notice = type == TwitchSupport.Notice;
            if (notice)
            {
                if (!SubscriptionAlerts || TwitchSupport.Describe(chat).kind == SupportBurst.None) return;
                if (string.IsNullOrEmpty(postId))
                {
                    postId = metadata?.Value<string>("message_id");
                    if (string.IsNullOrEmpty(postId)) return;
                    chat["message_id"] = postId;
                }
            }
            if ((!notice && type != Post) || postId == null || room.Deleted.Contains(postId)) return;
            // In Shared Chat, the origin's own notification retains its power-up and moderation IDs.
            string? source = chat.Value<string>("source_broadcaster_user_login");
            if (source != null && !string.Equals(source, login, StringComparison.OrdinalIgnoreCase) && rooms.ContainsKey(source)) return;
            string originId = chat.Value<string>("source_message_id") ?? postId;
            if (!Remember("post/" + (source ?? login) + "/" + originId)) return;
            if (notice && (chat["community_sub_gift"] as JObject ?? chat["shared_chat_community_sub_gift"] as JObject)
                ?.Value<string>("id") is string giftId && giftId.Length>0 && !Remember("gift/"+(source ?? login)+"/"+giftId)) return;
            string userId = chat.Value<string>("chatter_user_id") ?? "";
            if (dated && (timestamp <= room.ClearedThrough || (room.UserClears.TryGetValue(userId, out var cutoff) && timestamp <= cutoff))) return;
            // Filter before queuing, formatting emotes or firing alert particles.
            // Moderation notifications above must still reach the feed.
            if (bots.Ignores(chat.Value<string>("chatter_user_login")) ||
                bots.Ignores(chat.Value<string>("chatter_user_name"))) return;
            var content = chat["message"] as JObject;
            string? text = content?.Value<string>("text");
            if (!notice && string.IsNullOrWhiteSpace(text) && TwitchSupport.Bits(chat) == 0) return;
            if (string.IsNullOrWhiteSpace(text) && content?["fragments"] is JArray fragments)
                text = string.Concat(fragments.Select(part => part.Value<string>("text")));
            if (bots.BlocksMessage(text)) return;
            if (notice && (chat["sub_gift"] as JObject ?? chat["shared_chat_sub_gift"] as JObject) is { } gift &&
                bots.BlocksMessage(gift.Value<string>("recipient_user_name"))) return;
            bool showOrigin = label != null || source != null || chat.Value<bool?>("is_source_only").HasValue;
            rooms.TryGetValue(source ?? login, out var originRoom);
            if (QueuePost != null)
            {
                // Keep the moderation owner even before a second room joins.
                QueuePost(chat, timestamp, showOrigin, originRoom?.ProfileUrl, login);
                return;
            }
            var post = FormatPost?.Invoke(chat, timestamp, showOrigin, originRoom?.ProfileUrl) ??
                ChatMessage.FromEvent(chat, artwork, timestamp, showOrigin: showOrigin);
            post.Channel = login;
            message(post);
        }

        private static string? Kind(JObject frame) => frame["metadata"]!.Value<string>("message_type");

        private static async Task<(ClientWebSocket Socket, string Id, TimeSpan Timeout)> Open(Uri url, CancellationToken stop)
        {
            var ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.Zero; // Twitch sends WebSocket pings; .NET replies automatically.
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                await ws.ConnectAsync(url, timeout.Token);
                var frame = await new EventReader().Read(ws, TimeSpan.FromSeconds(10), stop);
                if (Kind(frame) != "session_welcome") throw new IOException("Missing Twitch session welcome.");
                var session = frame["payload"]!["session"]!;
                return (ws, session.Value<string>("id")!,
                    TimeSpan.FromSeconds(session.Value<int>("keepalive_timeout_seconds") + 2));
            }
            catch { ws.Dispose(); throw; }
        }

        private sealed class EventReader
        {
            private readonly byte[] buffer = new byte[8192];
            private int lastYield = Environment.TickCount;

            public async Task<JObject> Read(WebSocket ws, TimeSpan limit, CancellationToken stop)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(limit);
                var segment = new ArraySegment<byte>(buffer);
                MemoryStream? fragments = null;
                try
                {
                    while (true)
                    {
                        var receive = ws.ReceiveAsync(segment, timeout.Token);
                        // Already-buffered frames can otherwise monopolize the relay or editor UI.
                        if (receive.IsCompleted && SynchronizationContext.Current != null && unchecked(Environment.TickCount - lastYield) >= 8)
                        {
                            await Task.Yield();
                            lastYield = Environment.TickCount;
                        }
                        var part = await receive.ConfigureAwait(false);
                        if (part.MessageType == WebSocketMessageType.Close) throw new IOException("Twitch closed the socket.");
                        if (fragments == null && part.EndOfMessage)
                        {
                            using var single = new MemoryStream(buffer, 0, part.Count, false);
                            using var text = new StreamReader(single, Encoding.UTF8);
                            return ReadObject(text);
                        }
                        fragments ??= new MemoryStream();
                        if (fragments.Length + part.Count > 1_048_576) throw new InvalidDataException("Twitch event exceeded 1 MiB.");
                        fragments.Write(buffer, 0, part.Count);
                        if (part.EndOfMessage) break;
                    }
                    fragments.Position = 0;
                    using var fragmented = new StreamReader(fragments, Encoding.UTF8);
                    return ReadObject(fragmented);
                }
                finally { fragments?.Dispose(); }
            }
        }

        private async Task<JObject> Form(string path, Dictionary<string, string> fields, CancellationToken stop)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Identity + path) { Content = new FormUrlEncodedContent(fields) };
            return await Send(request, stop);
        }

        private async Task<JObject> Api(HttpMethod method, string path, object? body, CancellationToken stop)
        {
            while (true)
            {
                using var request = new HttpRequestMessage(method, Helix + path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                request.Headers.Add("Client-Id", clientId);
                if (body != null) request.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
                try { return await Send(request, stop); }
                catch (TwitchHttpException ex) when (ex.RetryDelay.HasValue)
                {
                    await Task.Delay(ex.RetryDelay.Value, stop);
                }
            }
        }

        private async Task<JObject> Send(HttpRequestMessage request, CancellationToken stop)
        {
            using var response = await http.SendAsync(request, stop);
            if (response.StatusCode == HttpStatusCode.NoContent && request.Method == HttpMethod.Delete) return new JObject();
            using var text = new StringReader(await response.Content.ReadAsStringAsync());
            if (response.IsSuccessStatusCode) return ReadObject(text);
            string detail = response.ReasonPhrase ?? "Request failed";
            try
            {
                var error = ReadObject(text);
                detail = error.Value<string>("message") ?? error.Value<string>("error") ?? detail;
            }
            catch (JsonException) { }
            TimeSpan? retry = null;
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                retry = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow;
                if (!retry.HasValue && response.Headers.TryGetValues("Ratelimit-Remaining", out var left) && left.FirstOrDefault() == "0" &&
                    response.Headers.TryGetValues("Ratelimit-Reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out var epoch))
                    retry = DateTimeOffset.FromUnixTimeSeconds(epoch) - DateTimeOffset.UtcNow;
                if (retry < TimeSpan.FromSeconds(1)) retry = TimeSpan.FromSeconds(1);
            }
            throw new TwitchHttpException(response.StatusCode, detail, retry);
        }

        private static JObject ReadObject(TextReader text)
        {
            using var json = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None };
            return JObject.Load(json);
        }

        private sealed class MissingChatPermissionException : InvalidOperationException
        {
            public MissingChatPermissionException() : base("Twitch did not grant permission to read chat.") { }
        }

        private sealed class TwitchHttpException : HttpRequestException
        {
            public readonly HttpStatusCode Status;
            public readonly TimeSpan? RetryDelay;
            public bool InvalidRefreshToken => (Status == HttpStatusCode.BadRequest || Status == HttpStatusCode.Unauthorized) &&
                (Message.IndexOf("invalid refresh token", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 Message.IndexOf("invalid_grant", StringComparison.OrdinalIgnoreCase) >= 0);
            public TwitchHttpException(HttpStatusCode status, string detail, TimeSpan? retryDelay) : base($"Twitch {(int)status}: {detail}")
            {
                Status = status;
                RetryDelay = retryDelay;
            }
        }
    }
}
