using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace ChatAvi
{
    public class TwitchSupportTests
    {
        private readonly List<ChatMessage> posts = new();
        private TwitchChat chat = null!;

        [SetUp]
        public void Setup()
        {
            posts.Clear();
            chat=new TwitchChat("client","puck",ChatArtwork.FromJson("{\"items\":[]}"),new ChatBotFilter());
        }

        private void Send(object fields,string type=TwitchSupport.Notice)
        {
            var data=JObject.FromObject(fields);
            data["broadcaster_user_login"]="puck";
            var frame = new JObject
            {
                ["metadata"]=new JObject { ["message_id"]=Guid.NewGuid().ToString() },
                ["payload"]=new JObject { ["subscription"]=new JObject { ["type"]=type }, ["event"]=data }
            };
            chat.Deliver(frame,posts.Add,r=>posts.RemoveAll(r.Matches));
        }

        [Test]
        public void CheerNeedsMetadataAndDoesNotCountBothFragmentsAndTotal()
        {
            const string type="channel.chat.message";
            Send(new {message_id="1",chatter_user_name="A",badges=new[]{new {set_id="bits",id="100"}},
                message=new{text="Cheer100"}},type);
            Assert.That(posts.Single().Burst,Is.EqualTo(SupportBurst.None));
            var cheer=new { type="cheermote", text="Cheer500", cheermote=new{bits=500} };
            var message=new {text="Cheer500 Cheer500 wow",fragments=new object[]{cheer,cheer,new {type="text",text=" wow"}}};
            Send(new {message_id="2",chatter_user_name="B",cheer=new{bits=1000},message},type);
            Send(new {message_id="3",chatter_user_name="C",message},type);
            Assert.That(posts.Count,Is.EqualTo(3));
            foreach(var post in posts.Skip(1))
            {
                Assert.That(post.Burst,Is.EqualTo(SupportBurst.Teal));
                Assert.That(post.Body,Is.EqualTo(TwitchSupport.Cheer(1000)+" - wow"));
                var row=FeedLayout.Wrap(post.Name,post.Body,"","",(g,b)=>5,_=>10,post.Effect).First();
                Assert.That(row.Background,Is.EqualTo(ChatEffect.None));
                Assert.That(post.BurstSlot,Is.EqualTo(-1));
            }
        }

        [Test]
        public void AlertIconsStayWithTheActionOrAmountInEveryTheme()
        {
            string icon=char.ConvertFromUtf32(FeedLayout.SymbolBase+19);
            foreach (ChatTheme theme in Enum.GetValues(typeof(ChatTheme)))
            foreach (var (kind,lead) in new[] {
                (SupportBurst.Teal, "1,000 Bits"), (SupportBurst.Resub, "Resubscribed"),
                (SupportBurst.Sub, "Subscribed"), (SupportBurst.Bundle, "Gifted 10 subs"),
                (SupportBurst.Gift,"Gifted a sub") })
            {
                // Include a name that leaves room for just the icon, and another
                // that ends the row exactly on the space in the Bits amount.
                for (int n=3; n<=25; n++)
                {
                    string detail=kind==SupportBurst.Resub ? " for 12 months (Tier 2)" : " (Tier 1)";
                    var post=new ChatMessage(new string('A',n),icon+" "+lead+detail+" - hi","","") {Burst=kind};
                    var rows=FeedLayout.WrapPost(post,theme,"",(g,b)=>9,slot=>19).ToArray();
                    var row=rows.Single(r=>r.Glyphs.Take(r.ContentCells).Contains((byte)FeedLayout.FirstBank));
                    int start=Array.IndexOf(row.Glyphs,(byte)FeedLayout.FirstBank);
                    var text=row.Glyphs.Take(row.ContentCells).Skip(start+3).Take(lead.Length);
                    Assert.That(text,Is.EqualTo(lead.Select(c=>(byte)(c-' '))),theme+" / "+lead+" / "+n);
                    var lines=rows.Select(r=>new string(r.Glyphs.Take(r.ContentCells).Select(g=>(char)(' '+g)).ToArray())).ToArray();
                    Assert.That(lines.Any(line=>line.Contains(kind==SupportBurst.Resub?"(Tier 2)":"(Tier 1)")),Is.True);
                    if (kind==SupportBurst.Resub) Assert.That(lines.Any(line=>line.Contains("12 months")),Is.True);
                    Assert.That(rows.Count(r=>!r.IsContinuation),Is.EqualTo(1));
                    if (row!=rows[0] && rows[0].NameLength>0) Assert.That(rows[0].SenderOnly,Is.True);
                }
            }
        }

        [Test]
        public void EveryAlertUsesNormalThemeRowsAndKeepsItsBurst()
        {
            Send(new{message_id="cheer",cheer=new{bits=100},message=new{text="Hello"}},"channel.chat.message");
            Send(new{message_id="new",notice_type="sub",sub=new{is_prime=true}});
            Send(new{message_id="repeat",notice_type="resub",resub=new{cumulative_months=12}});
            Send(new{message_id="one",notice_type="sub_gift",sub_gift=new{recipient_user_name="Sky"}});
            Send(new{message_id="many",notice_type="community_sub_gift",community_sub_gift=new{total=10}});
            Assert.That(posts.Count,Is.EqualTo(5));
            foreach(var post in posts)
            foreach(ChatTheme theme in Enum.GetValues(typeof(ChatTheme)))
            {
                Assert.That(post.Burst,Is.Not.EqualTo(SupportBurst.None));
                var rows=FeedLayout.WrapPost(post,theme,"",(g,b)=>9,slot=>19).ToArray();
                Assert.That(rows,Is.Not.Empty);
                Assert.That(rows.All(r=>r.Background==ChatEffect.None && r.ContentCells==FeedLayout.Columns),Is.True);
            }
        }

        [Test]
        public void MixedCheermotesRetainTheirOwnTiersAndLargestSuppliesParticles()
        {
            var art=ChatArtwork.FromJson("{'items':["+
                "{'provider':'cheermote','name':'cheer100','id':'cheer/100','scope':'global','slot':75},"+
                "{'provider':'cheermote','name':'kappa100','id':'kappa/100','scope':'global','slot':76},"+
                "{'provider':'cheermote','name':'cheer1000','id':'cheer/1000','scope':'global','slot':77}]}");
            object Cheer(string prefix,int bits)=>new {type="cheermote",cheermote=new{prefix,bits,tier=100}};
            var e=JObject.FromObject(new { broadcaster_user_login="puck",chatter_user_name="A",message_id="foo",
                cheer=new{bits=1100},message=new{fragments=new[]{Cheer("cheer",400),Cheer("KAPPA",700)}}});
            var post=ChatMessage.FromEvent(e,art,default);
            Assert.That(post.BurstSlot,Is.EqualTo(76));
            Assert.That(post.Body,Is.EqualTo("1,100 Bits - "+art.Cheermote("cheer",400)+"400 "+art.Cheermote("kappa",700)+"700"));
            Assert.That(art.Text("puck","cheer100",true),Is.EqualTo("cheer100"));
            Assert.That(art.Cheermote("other",400),Is.EqualTo(art.Cheermote("cheer",100)));
            Assert.That(ChatArtwork.Literal(art.Cheermote("cheer",100)),Is.EqualTo("?"));
        }

        [Test]
        public void SharedResubsPreferTheSourceBadgeAndFallbackToNearestMonthInPlan()
        {
            var art=ChatArtwork.FromJson("{'items':["+
                "{'provider':'badge','id':'subscriber/2003','scope':'puck','slot':15},"+
                "{'provider':'badge','id':'subscriber/2006','scope':'puck','slot':16},"+
                "{'provider':'badge','id':'subscriber/2003','scope':'other','slot':17},"+
                "{'provider':'badge','id':'subscriber/3','scope':'puck','slot':18}]}");
            var e=JObject.FromObject(new{broadcaster_user_login="other",source_broadcaster_user_login="puck",
                notice_type="shared_chat_resub",shared_chat_resub=new{cumulative_months=7,sub_tier="2000"}});
            var post=ChatMessage.FromEvent(e,art,default);
            Assert.That(post.BurstSlot,Is.EqualTo(16));
            Assert.That(ChatArtwork.SlotAt(post.Body,0),Is.EqualTo(16));
            e["source_badges"]=JArray.FromObject(new[]{new{set_id="subscriber",id="2003"}});
            post=ChatMessage.FromEvent(e,art,default);
            Assert.That(post.BurstSlot,Is.EqualTo(15));
            Assert.That(ChatArtwork.SlotAt(post.Badges,0),Is.EqualTo(15));
            Assert.That(post.Body,Does.StartWith("Resubscribed"));
        }

        [Test]
        public void OneGiftBombEvenWithRecipientNoticesAndSharedChat()
        {
            var batch=new {id="batch",total=50,sub_tier="2000"};
            Send(new {message_id="x",notice_type="community_sub_gift",chatter_is_anonymous=true,community_sub_gift=batch});
            for(int i=0;i<50;i++)Send(new {message_id="gift"+i,notice_type="sub_gift",
                sub_gift=new{recipient_user_name="user"+i,community_gift_id="batch"}});
            Send(new {message_id="duplicate",notice_type="community_sub_gift",community_sub_gift=batch});
            Send(new {message_id="tier",notice_type="bits_badge_tier",bits_badge_tier=new{tier=1000}});
            Assert.That(posts.Single().Name,Is.EqualTo("Anonymous"));
            Assert.That(posts.Single().Body,Is.EqualTo("Gifted 50 subs (Tier 2)"));
            Assert.That(posts.Single().Burst,Is.EqualTo(SupportBurst.Bundle));
            foreach(string id in new[]{"a","b"})
                Send(new {message_id=id,notice_type="shared_chat_sub_gift",source_broadcaster_user_login="other",
                    source_message_id="same",shared_chat_sub_gift=new {recipient_user_name="Lee",sub_tier="1000"}});
            Assert.That(posts.Count,Is.EqualTo(2));
            Assert.That(posts.Last().Body,Does.Contain("Lee"));
            Assert.That(posts.Last().Origin,Is.EqualTo("other"));
        }

        [Test]
        public void EmptyPrimeAndResubTextSurviveAndRespectModeration()
        {
            Send(new {message_id="sub",notice_type="sub",chatter_user_name="A",sub=new{is_prime=true}});
            Send(new {message_id="resub",notice_type="resub",chatter_user_name="B",message=new{text="Love this!"},
                resub=new{cumulative_months=12,sub_tier="3000"}});
            Assert.That(posts[0].Body,Is.EqualTo("Subscribed (Prime)"));
            Assert.That(posts[1].Body,Is.EqualTo("Resubscribed for 12 months (Tier 3) - Love this!"));
            Send(new {message_id="sub"},"channel.chat.message_delete");
            Assert.That(posts.Single().Burst,Is.EqualTo(SupportBurst.Resub));
            chat.SubscriptionAlerts=false;
            Send(new {message_id="other",notice_type="sub",sub=new{is_prime=true}});
            Assert.That(posts.Count,Is.EqualTo(1));
            Assert.That(chat.RoomLimit,Is.EqualTo(75));
            chat.SubscriptionAlerts=true;
            Assert.That(chat.RoomLimit,Is.EqualTo(60));
        }
    }
}
