#nullable enable
using System;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ChatAvi
{
    internal enum ChatEffect { None, EmoteParty, RainbowEclipse, CosmicAbyss, Highlight, Gigantify }

    internal sealed class ChatMessage
    {
        public readonly string Name, Color;
        public string Badges { get; private set; }
        // Channel owns moderation. In Twitch Shared Chat the visible origin can be a different room.
        public string Channel { get; internal set; } = "";
        // Platform marks belong to the sender, independently of room artwork and badges.
        internal string PlatformPrefix { get; set; } = "";
        public string SenderPrefix => PlatformPrefix + (origin.Length == 0 ? "" : originIcon ?? "#" + origin + " ") + Badges;
        private string origin = "";
        private string? originIcon;
        private string sampleOrigin = "";
        private string sampleIcon = "";
        internal string Origin => sampleOrigin.Length > 0 ? sampleOrigin : origin;
        internal string OriginIcon => sampleOrigin.Length > 0 ? sampleIcon : originIcon ?? "";
        internal DateTimeOffset DisplayTime { get; }

        internal void SetSourceLabel(string platform, string room)
        {
            origin = room.Length > 0 ? platform + " " + room : platform;
            originIcon = room.Length > 0 ? "[" + room + "] " : "";
        }

        internal void SetSampleOrigin(string login, ChatArtwork art)
        {
            sampleOrigin = login;
            sampleIcon = art.ChannelIcon(login) ?? "";
        }

        public bool SetOriginIcon(string login, string icon)
        {
            if (origin != login || originIcon == icon) return false;
            originIcon = icon;
            return true;
        }
        public string Body { get; private set; }
        public readonly string Id, UserId;
        public readonly DateTimeOffset SentAt;
        public readonly ChatEffect Effect;
        public SupportBurst Burst { get; internal set; }
        public int BurstSlot { get; internal set; } = -1;
        public int EffectSlot { get; private set; }

        public bool RefreshArtwork(ChatMessage next)
        {
            if (Body == next.Body && EffectSlot == next.EffectSlot && originIcon == next.originIcon && Badges == next.Badges) return false;
            Badges = next.Badges;
            originIcon = next.originIcon;
            Body = next.Body;
            EffectSlot = next.EffectSlot;
            return true;
        }

        public ChatMessage(string name, string body, string color, string badges, string id = "", string userId = "", DateTimeOffset sentAt = default,
            ChatEffect effect = ChatEffect.None, int effectSlot = -1)
        {
            Name = name;
            Body = body;
            Color = color;
            Badges = badges;
            Id = id;
            UserId = userId;
            SentAt = sentAt;
            DisplayTime = sentAt == default ? DateTimeOffset.Now : sentAt;
            Effect = effect;
            EffectSlot = effectSlot;
        }

        private static ChatEffect ReadEffect(JToken e) => e.Value<string>("message_type") switch
        {
            "power_ups_gigantified_emote" => ChatEffect.Gigantify,
            "power_ups_message_effect" => e.Value<string>("channel_points_animation_id") switch
            {
                "emote-party" or "simmer" => ChatEffect.EmoteParty,
                "rainbow-eclipse" => ChatEffect.RainbowEclipse,
                "cosmic-abyss" => ChatEffect.CosmicAbyss,
                _ => ChatEffect.Highlight
            },
            _ => ChatEffect.None
        };

        private static int PartySlot(string body, ChatArtwork art)
        {
            for (int i = 0; i + 1 < body.Length; i++)
                if (ChatArtwork.SlotAt(body, i) is int slot) return slot;
            return ChatArtwork.SlotAt(art.Emote("25", "Kappa"), 0) ?? -1;
        }

        public static ChatMessage Sample(string name, string body, string color, string badges, ChatEffect effect, ChatArtwork art)
        {
            int slot = -1;
            if (effect == ChatEffect.Gigantify)
            {
                body = body.TrimEnd();
                if (ChatArtwork.SlotAt(body, body.Length - 2) is int last)
                {
                    slot = last;
                    body = body.Substring(0, body.Length - 2).TrimEnd();
                }
                else slot = ChatArtwork.SlotAt(art.Emote("81274", "VoHiYo"), 0) ?? -1;
            }
            if (effect == ChatEffect.EmoteParty) slot = PartySlot(body, art);
            return new ChatMessage(name, body, color, badges, effect: effect, effectSlot: slot);
        }

        public static ChatMessage FromEvent(JToken e, ChatArtwork art, DateTimeOffset sentAt,
            Func<string,string?>? native = null, Func<string,string,string?>? thirdParty = null,
            bool showOrigin = false, Func<string?>? liveProfile = null)
        {
            string room = e.Value<string>("broadcaster_user_login")!.ToLowerInvariant();
            string? source = e.Value<string>("source_broadcaster_user_login")?.ToLowerInvariant();
            string origin = source ?? room;
            string? channelIcon = showOrigin ? art.ChannelIcon(origin) ?? liveProfile?.Invoke() : null;
            var sourceBadges = source == null ? null : e["source_badges"] as JArray;
            var badges = new StringBuilder();
            var eventBadges = sourceBadges ?? e["badges"] as JArray;
            if (eventBadges is JArray list)
                foreach (var b in list)
                    badges.Append(art.Badge(sourceBadges != null ? origin : room, b.Value<string>("set_id")!, b.Value<string>("id")!));

            var message = e["message"] as JObject ?? new JObject();
            int bits = TwitchSupport.Bits(e);
            var (burst,label) = e["notice_type"] != null ? TwitchSupport.Describe(e) : (SupportBurst.None,"");
            if (bits>0) { burst=TwitchSupport.Gem(bits); label=TwitchSupport.Cheer(bits); }
            string supportIcon = bits == 0 && burst != SupportBurst.None
                ? TwitchSupport.SubscriptionIcon(art, origin, e, eventBadges, burst) : "";
            int largestCheer = 0;
            bool multipleCheers = false;
            var body = new StringBuilder();
            ChatEffect effect = ReadEffect(e);
            int slot = -1;
            if (message["fragments"] is JArray parts)
            {
                multipleCheers = bits > 0 && parts.Count(p=>p["cheermote"] is JObject) > 1;
                var last = effect == ChatEffect.Gigantify ? parts.LastOrDefault(p => !string.IsNullOrWhiteSpace(p.Value<string>("text"))) : null;
                foreach (var part in parts)
                {
                    string text = part.Value<string>("text") ?? "";
                    string? type = part.Value<string>("type");
                    if (bits > 0 && type == "cheermote")
                    {
                        if (part["cheermote"] is JObject cheer)
                        {
                            int amount = cheer.Value<int?>("bits") ?? bits;
                            string icon = art.Cheermote(cheer.Value<string>("prefix") ?? "cheer", amount,
                                cheer.Value<int?>("tier") ?? 0);
                            // Keep mixed Cheers at their individual tiers. For the
                            // single burst, use the largest contribution in the post.
                            if (amount > largestCheer) { supportIcon = icon; largestCheer = amount; }
                            if (multipleCheers && icon.Length > 0) body.Append(icon).Append(amount).Append(' ');
                        }
                        continue;
                    }
                    if (type == "emote" && part["emote"] is JObject emote)
                    {
                        string symbol = art.Emote(emote.Value<string>("id")!, text, native);
                        if (part == last && ChatArtwork.SlotAt(symbol, 0) is int chosen) slot = chosen;
                        else body.Append(symbol);
                    }
                    else body.Append(type == "text" ? art.Text(origin, text, false, thirdParty) : ChatArtwork.Literal(text));
                }
            }
            if (body.Length == 0 && slot < 0 && (bits == 0 || message["fragments"] is not JArray {Count: >0}))
                body.Append(art.Text(origin, message.Value<string>("text") ?? "", false, thirdParty));
            string content = slot >= 0 ? body.ToString().TrimEnd() : body.ToString();
            if (effect == ChatEffect.EmoteParty) slot = PartySlot(content, art);
            if (burst != SupportBurst.None)
            {
                if (bits > 0 && supportIcon.Length == 0) supportIcon = art.Cheermote("cheer", bits);
                if (supportIcon.Length > 0 && !multipleCheers && !badges.ToString().Contains(supportIcon))
                    label = supportIcon + " " + label;
                content = TwitchSupport.WithMessage(label,content);
            }
            string? name = e.Value<string>("chatter_user_name");
            if (string.IsNullOrWhiteSpace(name) || e.Value<bool?>("chatter_is_anonymous")==true) name="Anonymous";
            return new ChatMessage(ChatArtwork.Literal(name!), content,
                e.Value<string>("color") ?? "", badges.ToString(), e.Value<string>("message_id")!,
                e.Value<string>("chatter_user_id") ?? "", sentAt, effect, slot)
            {
                Burst = burst,
                BurstSlot = ChatArtwork.SlotAt(supportIcon, 0) ?? -1,
                origin = showOrigin ? origin : "",
                originIcon = channelIcon
            };
        }
    }

    internal sealed class ChatRemoval
    {
        public static readonly ChatRemoval Room = new(null, null, default);
        private readonly string? messageId, userId, channel;
        private readonly DateTimeOffset through;

        private ChatRemoval(string? messageId, string? userId, DateTimeOffset through, string? channel = null)
        {
            this.messageId = messageId;
            this.userId = userId;
            this.through = through;
            this.channel = channel;
        }

        public static ChatRemoval Message(string id, string? channel = null) => new(id, null, default, channel);
        public static ChatRemoval User(string id, DateTimeOffset through, string? channel = null) => new(null, id, through, channel);
        public static ChatRemoval ClearChannel(string channel, DateTimeOffset through) => new(null, null, through, channel);
        public bool Matches(ChatMessage post) => Matches(post.Channel, post.Id, post.UserId, post.SentAt);
        public bool Matches(string postChannel, string postId, string postUser, DateTimeOffset sentAt) =>
            this == Room || ((channel == null || channel == postChannel) &&
            (messageId != null ? postId == messageId : (userId == null || postUser == userId) && sentAt <= through));
    }
}
