#nullable enable
using System;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ChatAvi
{
    // The five gem colours are followed by the four subscription animations.
    // Keep these values in step with the Support celebrations FX layer.
    internal enum SupportBurst { None, Silver, Purple, Teal, Blue, Red, Sub, Resub, Gift, Bundle }

    internal static class TwitchSupport
    {
        public const string Notice = "channel.chat.notification";

        public static int Bits(JToken e)
        {
            if (e["cheer"] is JObject cheer && cheer.Value<int?>("bits") is int total && total > 0) return total;
            long sum = 0;
            if (e["message"] is JObject message && message["fragments"] is JArray fragments)
                foreach (var part in fragments)
                    if (part["cheermote"] is JObject c && c.Value<int?>("bits") is int n && n > 0) sum += n;
            return (int)Math.Min(int.MaxValue,sum);
        }

        public static SupportBurst Gem(int bits) => bits >= 10000 ? SupportBurst.Red : bits >= 5000 ? SupportBurst.Blue :
            bits >= 1000 ? SupportBurst.Teal : bits >= 100 ? SupportBurst.Purple : SupportBurst.Silver;

        public static string Cheer(int bits) => bits.ToString("N0", CultureInfo.InvariantCulture)
            + (bits == 1 ? " Bit" : " Bits");

        public static string SubscriptionIcon(ChatArtwork art, string room, JToken e, JArray? badges, SupportBurst kind)
        {
            bool gift = kind == SupportBurst.Gift || kind == SupportBurst.Bundle;
            string set = gift ? "sub-gifter" : "subscriber";
            bool anonymous = e.Value<bool?>("chatter_is_anonymous") == true;
            if (!anonymous && badges != null)
                foreach (var b in badges)
                    if (b.Value<string>("set_id") == set && b.Value<string>("id") is string id)
                    {
                        string actual = art.Badge(room, set, id);
                        if (actual.Length != 0) return actual;
                    }

            var detail = Detail(e).detail;
            if (gift)
            {
                int count = anonymous ? 1 : detail?.Value<int?>("cumulative_total")
                    ?? (kind == SupportBurst.Bundle ? detail?.Value<int?>("total") ?? 1 : 1);
                return art.SupportBadge("global", set, Math.Max(1, count));
            }
            int tier = detail?.Value<string>("sub_tier") switch { "2000" => 2000, "3000" => 3000, _ => 0 };
            int months = kind == SupportBurst.Resub ? Math.Clamp(detail?.Value<int?>("cumulative_months") ?? 0, 0, 999) : 0;
            return art.SupportBadge(room, set, tier + months);
        }

        private static string Tier(JObject detail) => detail.Value<bool?>("is_prime") == true ? "Prime" :
            detail.Value<string>("sub_tier") switch { "1000" => "Tier 1", "2000" => "Tier 2", "3000" => "Tier 3", _ => "" };

        private static string Plan(string tier) => tier.Length == 0 ? "" : " (" + tier + ")";

        private static (string type, JObject? detail) Detail(JToken e)
        {
            string key = e.Value<string>("notice_type") ?? "";
            string type = key.StartsWith("shared_chat_",StringComparison.Ordinal) ? key.Substring(12) : key;
            return (type, e[key] as JObject ?? e[type] as JObject);
        }

        public static (SupportBurst kind, string label) Describe(JToken e)
        {
            var (type, detail) = Detail(e);
            if (detail == null) return (SupportBurst.None,"");
            string tier = Tier(detail);
            switch (type)
            {
                case "sub":
                    return (SupportBurst.Sub, (detail.Value<bool?>("is_free_trial")==true ? "Started a trial" : "Subscribed") + Plan(tier));
                case "resub":
                    int months = detail.Value<int?>("cumulative_months") ?? 0;
                    string duration = months > 0 ? " for " + months + (months==1 ? " month" : " months") : "";
                    return (SupportBurst.Resub,"Resubscribed" + duration + Plan(tier));
                case "sub_gift":
                    // The bundle announcement represents these individual recipient messages.
                    if (!string.IsNullOrEmpty(detail.Value<string>("community_gift_id"))) break;
                    string recipient = ChatArtwork.Literal(detail.Value<string>("recipient_user_name") ?? "");
                    return (SupportBurst.Gift,"Gifted a sub" + (recipient.Length>0 ? " to "+recipient : "") + Plan(tier));
                case "community_sub_gift":
                    int total = detail.Value<int?>("total") ?? 0;
                    if (total < 1) break;
                    return (SupportBurst.Bundle,"Gifted " + total + (total==1 ? " sub" : " subs") + Plan(tier));
            }
            return (SupportBurst.None,"");
        }

        public static string WithMessage(string label,string message) =>
            string.IsNullOrWhiteSpace(message) ? label : label + " - " + message.Trim();

        // Only bind words in the generated alert, leaving the viewer's text
        // and the original message used for moderation and replay unchanged.
        public static string LayoutBody(ChatMessage post)
        {
            if (post.Burst == SupportBurst.None) return post.Body;
            int split = post.Body.IndexOf(" - ", StringComparison.Ordinal);
            string label = split < 0 ? post.Body : post.Body.Substring(0,split);
            int firstWords = post.Burst switch
            {
                SupportBurst.Gift or SupportBurst.Bundle => 3, // Gifted 10 subs
                SupportBurst.Sub or SupportBurst.Resub => 1,
                _ => 2 // 1,000 Bits
            };
            if (ChatArtwork.SlotAt(label,0).HasValue) firstWords++;
            var words = label.Split(' ');
            var text = new StringBuilder(post.Body.Length).Append(words[0]);
            for (int i=1; i<words.Length; i++)
            {
                bool join = i < firstWords || words[i-1] == "(Tier" || words[i] is "month" or "months";
                text.Append(join ? '\u00a0' : ' ').Append(words[i]);
            }
            if (split >= 0) text.Append(post.Body,split,post.Body.Length-split);
            return text.ToString();
        }
    }
}
