#nullable enable
using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ChatAvi
{
    internal sealed class TwitchPoll
    {
        internal readonly string Id, Title;
        internal readonly string[] Choices;
        internal readonly long[] Votes;
        private readonly int[]? displayedPercentages;
        internal readonly DateTimeOffset HideAt;
        internal readonly bool Final;

        internal TwitchPoll(string id, string title, string[] choices, long[] votes, DateTimeOffset hideAt, bool final = false,
            int[]? displayedPercentages = null)
        {
            Id = id; Title = title; Choices = choices; Votes = votes; HideAt = hideAt; Final = final;
            this.displayedPercentages = displayedPercentages;
        }

        internal int Percent(int i)
        {
            if (displayedPercentages != null) return displayedPercentages[i];
            double total = Votes.Sum(v => (double)v);
            return total == 0 ? 0 : (int)Math.Round(100d * Votes[i] / total, MidpointRounding.AwayFromZero);
        }
    }

    internal sealed class PollEvents
    {
        private string currentId = "";
        private DateTimeOffset started, watermark;
        private bool ended, showingResults;

        internal void Apply(string phase, JToken data, DateTimeOffset stamp, Action<TwitchPoll?> update)
        {
            if (phase != "begin" && phase != "progress" && phase != "end" && phase != "snapshot") return;
            string? id = data.Value<string>("id");
            if (string.IsNullOrEmpty(id) || !Time(data,"started_at",out var start) || start < started) return;
            bool terminal = phase == "end" || phase == "snapshot" && data.Value<string>("status") != "ACTIVE";
            bool retract = showingResults && terminal && phase == "end" && stamp >= watermark &&
                (string.Equals(data.Value<string>("status"),"archived",StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(data.Value<string>("status"),"terminated",StringComparison.OrdinalIgnoreCase));
            if (id == currentId && ((ended && !retract) || (!terminal && stamp < watermark))) return;
            TwitchPoll? poll = null;
            bool results = phase == "end" && string.Equals(data.Value<string>("status"),"completed",StringComparison.OrdinalIgnoreCase);
            if (!terminal || results)
            {
                string? title = data.Value<string>("title");
                if (string.IsNullOrEmpty(title) || !(data["choices"] is JArray choices) || choices.Count < 2 || choices.Count > 5) return;
                var names = choices.Select(c => c.Value<string>("title") ?? "").ToArray();
                if (names.Any(string.IsNullOrWhiteSpace)) return;
                DateTimeOffset hideAt;
                if (results) hideAt = stamp.AddSeconds(15);
                else if (Time(data,"ends_at",out var expires)) hideAt = expires.AddSeconds(3);
                else if (phase == "snapshot" && data.Value<int?>("duration") is int duration) hideAt = start.AddSeconds(duration + 3);
                else return;
                poll = new TwitchPoll(id!, title!, names, choices.Select(c => Math.Max(0, c.Value<long?>("votes") ?? 0)).ToArray(), hideAt, results);
            }
            currentId = id!; started = start; watermark = stamp; ended = terminal; showingResults = results;
            update(poll);
        }

        private static bool Time(JToken data, string key, out DateTimeOffset value) =>
            DateTimeOffset.TryParse(data.Value<string>(key),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out value);
    }
}
