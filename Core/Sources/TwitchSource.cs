using Newtonsoft.Json.Linq;

namespace ChatAvi;

// Twitch multiplexes its rooms on one EventSub connection. Keep its existing
// authentication, subscriptions and artwork lookup behind the source interface.
internal sealed class TwitchSource(TwitchChat client, Action<Uri, string> authorize, ChatArtwork artwork,
    Func<SupportBurst, AlertOutput> outputFor, Func<JToken, DateTimeOffset, bool, string?, string, ChatMessage> format) : IChatSource
{
    public async Task Listen(ChatSink sink, CancellationToken stop)
    {
        client.QueuePost = (data, sent, showOrigin, url, channel) =>
        {
            int bits = TwitchSupport.Bits(data);
            var kind = bits > 0 ? TwitchSupport.Gem(bits) :
                data["notice_type"] != null ? TwitchSupport.Describe(data).kind : SupportBurst.None;
            var output = outputFor(kind);
            if (output == AlertOutput.Off) return;
            sink.Post(new LivePost(channel, (string)data["message_id"]!, (string?)data["chatter_user_id"] ?? "", sent,
                () => output == AlertOutput.Particles
                    ? ChatMessage.FromEvent(data, artwork, sent)
                    : format(data, sent, showOrigin, url, channel),
                kind != SupportBurst.None, output));
        };
        try
        {
            await client.Run(authorize, sink.Status,
                post => sink.Post(new(post.Channel, post.Id, post.UserId, post.SentAt, () => post)), sink.Remove, stop);
        }
        finally { client.QueuePost = null; }
    }
}
