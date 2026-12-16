using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ChatAvi;

internal sealed partial class FeedPreview : IDisposable
{
    private readonly FeedHistory history;
    private readonly DispatcherQueueTimer animationClock;
    private readonly WriteableBitmap source = new(FeedLayout.Width * 2, FeedLayout.Height * 2);
    private readonly Bitmap surface;
    private readonly byte[] pixels;
    private readonly Stream pixelStream;

    // FeedHistory keeps each row in the same slot while it scrolls. Reuse its
    // transparent foreground until the slot or theme changes.
    private sealed class RowForeground
    {
        internal readonly Bitmap Pixels = new(FeedLayout.Width * 2, 58 * 2, PixelFormat.Format32bppPArgb);
        internal readonly List<(int Slot, RectangleF Bounds)> LiveIcons = [];
        internal FeedRow? Row;
        internal bool Light;
        internal ChatTheme Theme;
        internal float CardWidth;
        internal float LabelWidth;
    }

    private readonly RowForeground?[] foregrounds = new RowForeground[FeedLayout.Rows];
    private readonly StreamedEmotes stream;
    public FeedPreview(FeedHistory history, Microsoft.UI.Xaml.Controls.Image image, StreamedEmotes stream)
    {
        this.history = history;
        this.stream = stream;
        int stride = source.PixelWidth * 4;
        pixels = GC.AllocateArray<byte>(stride * source.PixelHeight, pinned: true);
        surface = new Bitmap(source.PixelWidth, source.PixelHeight, stride, PixelFormat.Format32bppPArgb,
            Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0));
        pixelStream = source.PixelBuffer.AsStream();
        image.Source = source;
        animationClock = image.DispatcherQueue.CreateTimer();
        animationClock.Interval = TimeSpan.FromMilliseconds(50);
        animationClock.Tick += (_, _) => Render();
    }
    internal ChatTheme Theme { get; set; }
    private bool LightInk => Theme is ChatTheme.LightCards or ChatTheme.MangaBalloons or ChatTheme.Newsprint;
    private bool Stacked => Theme is ChatTheme.LightCards or ChatTheme.Nameplates or ChatTheme.MangaBalloons or ChatTheme.Newsprint;
    private bool Cards => Theme == ChatTheme.Bubbles || Stacked;
    private int Margin => Theme == ChatTheme.MangaBalloons ? 10 : Cards ? 6 : 4;
    private readonly Lazy<Bitmap> themeType = new(() => FeedLayout.Image("ThemeType"));
    private readonly Bitmap _atlas = FeedLayout.Image("FeedAtlas");
    internal Bitmap IconAtlas { get; } = FeedLayout.Image("ChatIcons");
    private readonly Lazy<Bitmap> _frames = new(()=>FeedLayout.Image("ChatFrames"));
    private readonly Lazy<Bitmap> _extraFrames = new(()=>FeedLayout.Image("ChatExtraFrames"));
    internal HypeTrainStatus? Train { get; set; }
    internal PollFeed? Poll { get; set; }
    internal int[] TrainSeats { get; set; } = [];
    private readonly Lazy<Bitmap> _trainArt = new(() => FeedLayout.Image("TrainMotion"));
    private static readonly int[] WindowX = [62, 99, 122, 145, 182, 204];
    private readonly Bitmap _symbols = FeedLayout.Image("DrawingSymbols");
    public void Invalidate()
    {
        if (!animationClock.IsRunning) animationClock.Start();
    }

    private void Render()
    {
        bool animating;
        using (var g = Graphics.FromImage(surface))
        {
            g.ScaleTransform(2, 2);
            animating = Draw(g);
        }
        pixelStream.Position = 0;
        pixelStream.Write(pixels);
        source.Invalidate();
        if (!animating) animationClock.Stop();
    }

    private bool Draw(Graphics g)
    {
        using var background = new SolidBrush(Theme switch
        {
            ChatTheme.LightCards => Color.FromArgb(231,233,236),
            ChatTheme.Pixel => Color.FromArgb(17,27,26),
            ChatTheme.ChannelTabs => Color.FromArgb(24,27,36),
            ChatTheme.Nameplates => Color.FromArgb(39,36,53),
            ChatTheme.IrcLog => Color.FromArgb(16,27,29),
            ChatTheme.MangaBalloons => Color.FromArgb(229,223,212),
            ChatTheme.Newsprint => Color.FromArgb(246,240,220),
            ChatTheme.Bubbles => LightInk ? Color.FromArgb(233,237,242) : Color.FromArgb(18,23,31),
            _ => LightInk ? Color.FromArgb(250,249,252) : Color.FromArgb(24,24,28)
        });
        g.FillRectangle(background, 0, 0, FeedLayout.Width, FeedLayout.Height);
        int pinCount = (Train == null ? 0 : 3) + (Poll?.Rows.Length ?? 0);
        if (Theme is ChatTheme.FloatingChat or ChatTheme.MangaBalloons)
        {
            bool floating = Theme == ChatTheme.FloatingChat;
            using var pattern = new HatchBrush(floating ? HatchStyle.LargeCheckerBoard : HatchStyle.Percent05,
                floating ? Color.FromArgb(75,86,97) : Color.FromArgb(205,199,190),
                floating ? Color.FromArgb(83,95,106) : background.Color);
            int y = pinCount > 0 ? 8+pinCount*22 : 0;
            g.FillRectangle(pattern,0,y,FeedLayout.Width,FeedLayout.Height-y);
        }
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        long now = Environment.TickCount64;
        bool animating = Train != null;
        int firstVisible = Train != null ? 3 : 0;
        if (Train != null) DrawTrain(g, Train, now);
        if (Poll is { Rows.Length: > 0 } poll)
        {
            DrawPoll(g,poll.Rows,firstVisible);
            firstVisible += poll.Rows.Length;
        }
        // Anchor the newest line, then reserve space for each sender above it.
        Span<int> tops = stackalloc int[FeedLayout.Rows + 1];
        Span<int> shift = stackalloc int[FeedLayout.Rows];
        shift.Clear();
        tops[^1] = 8 + FeedLayout.Rows * 22;
        for (int r = FeedLayout.Rows-1; r >= firstVisible; r--)
        {
            var line = history.Lines[history.SlotAt(r)];
            tops[r] = tops[r+1] - FeedLayout.RowHeight(line,Theme);
        }
        var viewport = g.Save();
        int clipTop = 8 + firstVisible*22;
        g.SetClip(new RectangleF(0,clipTop,FeedLayout.Width,FeedLayout.Height-clipTop),CombineMode.Intersect);
        for (int first = firstVisible; first < FeedLayout.Rows;)
        {
            var line = history.Lines[history.SlotAt(first)];
            int end = first + 1;
            if (line != FeedRow.Blank && (Theme != ChatTheme.Classic || line.Background != ChatEffect.None))
            {
                while (end < FeedLayout.Rows)
                {
                    var next = history.Lines[history.SlotAt(end)];
                    if (!next.IsContinuation || next.Background != line.Background) break;
                    end++;
                }
                if (tops[end] <= clipTop) { first = end; continue; }
                if (line.Background != ChatEffect.None)
                {
                    int inset = line.IsContinuation ? 0 : Cards ? 4 : 2;
                    var bounds = RectangleF.FromLTRB(Margin,tops[first]+inset,250-Margin,tops[end]);
                    DrawBackdrop(g, line, bounds, now);
                    animating = true;
                }
                else if (Theme == ChatTheme.ChannelTabs)
                {
                    using var accent = new SolidBrush(line.ChannelLabel ? Color.FromArgb(59,61,79) : Color.FromArgb(145,130,201));
                    if (line.ChannelLabel) g.FillRectangle(accent,8,tops[first],234,1);
                    else g.FillRectangle(accent,12,tops[first],1.5f,tops[end]-tops[first]);
                }
                else if (Theme == ChatTheme.Newsprint && !line.IsContinuation)
                {
                    using var rule = new SolidBrush(Color.FromArgb(168,158,135));
                    g.FillRectangle(rule,10,tops[first],230,1);
                }
                else if (Theme == ChatTheme.Pixel)
                {
                    if (!line.IsContinuation && line.NameLength > 0)
                    {
                        using var mark = new SolidBrush(FeedLayout.ColorOf(line.Tint,false));
                        g.FillRectangle(mark,4,tops[first]+7,2,8);
                    }
                }
                else if (Cards && Theme != ChatTheme.Newsprint)
                {
                    var foreground = Foreground(history.SlotAt(first),line);
                    float full = FeedLayout.Width-2*Margin;
                    float width = end == first+1 && !line.IsContinuation && Theme != ChatTheme.LightCards
                        ? foreground.CardWidth : full;
                    if (Theme == ChatTheme.MangaBalloons && (line.Tint & 1) != 0)
                        shift[first] = (int)Math.Round(full-width);
                    var bounds = new RectangleF(Margin+shift[first],tops[first]+4,width,tops[end]-tops[first]-4);
                    DrawCard(g,bounds,line,foreground.LabelWidth);
                }
            }
            first = end;
        }
        // Draw the burst behind text and badges, inside the chat viewport.
        // The preview has no space outside the panel like the world avatar.
        animating |= DrawCelebration(g,now);
        for (int r = firstVisible; r < FeedLayout.Rows; r++)
        {
            int slot = history.SlotAt(r);
            var line = history.Lines[slot];
            if (line == FeedRow.Blank || tops[r+1] <= clipTop) continue;
            var foreground = Foreground(slot,line);

            var state = g.Save();
            g.ResetTransform();
            g.DrawImageUnscaled(foreground.Pixels, shift[r]*2, (tops[r]-8)*2);
            g.Restore(state);
            if (foreground.LiveIcons.Count == 0) continue;

            state = g.Save();
            g.TranslateTransform(shift[r],tops[r]-8);
            if (line.GiantSlice >= 0) g.SetClip(new RectangleF(4,GiantTop,242,22), CombineMode.Intersect);
            foreach (var icon in foreground.LiveIcons)
                animating |= DrawEmote(g, icon.Slot, icon.Bounds, now);
            g.Restore(state);
        }
        g.Restore(viewport);
        return animating;
    }

    private RowForeground Foreground(int slot, FeedRow line)
    {
        var foreground = foregrounds[slot] ??= new RowForeground();
        if (foreground.Row != line || foreground.Light != LightInk || foreground.Theme != Theme)
            PaintForeground(foreground,line);
        return foreground;
    }

    private int GiantTop => Theme == ChatTheme.MangaBalloons ? 1 : Theme == ChatTheme.Nameplates ? 4 : 8;

    private float TextOrigin(FeedRow line, bool label) => Theme switch
    {
        ChatTheme.MangaBalloons => 21,
        ChatTheme.Newsprint => 11,
        ChatTheme.Nameplates when label => 22,
        ChatTheme.ChannelTabs => line.ChannelLabel ? 6 : 21,
        ChatTheme.IrcLog => line.IsContinuation ? 31 : 7,
        _ => Cards ? 16 : FeedLayout.Margin + (line.IsContinuation ? FeedLayout.ContinuationIndent : 0)
    };

    private void PaintForeground(RowForeground foreground, FeedRow line)
    {
        foreground.LiveIcons.Clear();
        using var g = Graphics.FromImage(foreground.Pixels);
        g.Clear(Color.Transparent);
        g.ScaleTransform(2, 2);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        if (line.GiantSlice >= 0) g.SetClip(new RectangleF(4,GiantTop,242,22));
        var catalog = ChatArtwork.Current;
        bool pixel = Theme == ChatTheme.Pixel;
        var body = pixel ? Color.FromArgb(223,236,218) : LightInk ? Color.FromArgb(34,32,39) : Color.FromArgb(240,240,245);
        using var paint = new ImageAttributes();
        Color lastTint = Color.Empty;
        var nameColor = FeedLayout.ColorOf(line.Tint, LightInk);
        bool header = !line.IsContinuation && line.NameLength > 0;
        bool irc = Theme == ChatTheme.IrcLog;
        float headingScale = .76f;
        if (line.ChannelLabel && line.Glyphs[20] != 0)
        {
            bool hasIcon = ChatArtwork.IsBank(line.Glyphs[0]);
            float width = hasIcon ? catalog.At(ChatArtwork.Decode(line.Glyphs[0],line.Glyphs[1])).Width+2 : 0;
            for (int j = hasIcon ? 2 : 0; j < line.Glyphs.Length; j++) width += FeedLayout.Advance(line.Glyphs[j],true);
            headingScale = Math.Min(headingScale,237/width);
        }
        bool label = Stacked && header;
        float x = TextOrigin(line,label);
        float right = x;
        foreground.LabelWidth = 0;
        if (Theme == ChatTheme.Nameplates && label && line.Background == ChatEffect.None) nameColor = Color.FromArgb(33,31,48);
        if (Theme == ChatTheme.MangaBalloons) nameColor = Color.FromArgb(41,36,38);
        using var outline = new ImageAttributes();
        if (Theme == ChatTheme.FloatingChat)
            outline.SetColorMatrix(new ColorMatrix { Matrix00 = .06f, Matrix11 = .08f, Matrix22 = .12f });
        const float rowTop = 8;
        for (int i = 0; i < line.ContentCells; i++)
        {
            byte glyph = line.Glyphs[i];
            bool bold = i < line.NameLength || line.ChannelLabel;
            float scale = Theme switch
            {
                ChatTheme.ChannelTabs => line.ChannelLabel ? headingScale : .92f,
                ChatTheme.IrcLog => .91f,
                _ when label && bold => Theme == ChatTheme.LightCards ? .78f : .76f,
                ChatTheme.Nameplates or ChatTheme.MangaBalloons => .90f,
                _ => Cards ? .94f : 1
            };
            float centerY = rowTop + (header ? Theme switch
            {
                ChatTheme.Bubbles => 17,
                ChatTheme.LightCards => bold ? 14 : 32,
                ChatTheme.Nameplates => bold ? 13 : 33,
                ChatTheme.MangaBalloons => bold ? 17 : 34,
                ChatTheme.Newsprint => bold ? 12 : 31,
                _ => 11
            } : line.IsContinuation ? Theme switch
            {
                ChatTheme.MangaBalloons => 5,
                ChatTheme.Classic or ChatTheme.Pixel or ChatTheme.Nameplates or ChatTheme.Newsprint => 9,
                _ => 11
            } : 11);
            if (label)
            {
                if (i == line.NameLength-1 && glyph == 26) continue;
                if (i == line.NameLength)
                {
                    foreground.LabelWidth = x-TextOrigin(line,true)+12;
                    right = x = TextOrigin(line,false);
                    if (glyph == 0) continue;
                }
            }
            if (ChatArtwork.IsBank(glyph) && i + 1 < line.Glyphs.Length)
            {
                int slot=ChatArtwork.Decode(glyph, line.Glyphs[++i]);
                var icon = catalog.At(slot);
                var dest = new RectangleF(x,centerY-icon.Height*scale*.5f,icon.Width*scale,icon.Height*scale);
                if (line.GiantSlice >= 0)
                {
                    float giantScale = Math.Min(66f / icon.Height, 220f / icon.Width);
                    float h = icon.Height * giantScale;
                    dest = new RectangleF(20, GiantTop - line.GiantSlice * 22 + (66 - h) / 2, icon.Width * giantScale, h);
                }
                if (ChatArtwork.IsStream(slot) || catalog.AnimationAt(slot) != null)
                    foreground.LiveIcons.Add((slot, dest));
                else
                    DrawEmote(g, slot, dest, 0);
                x += (icon.Width + 2)*scale;
                right = x;
                continue;
            }
            var c = irc && header && i < 5 ? Color.FromArgb(143,173,171) : bold ? nameColor : body;
            if (glyph != 0 && c != lastTint)
            {
                paint.SetColorMatrix(new ColorMatrix { Matrix00 = c.R / 255f, Matrix11 = c.G / 255f, Matrix22 = c.B / 255f });
                lastTint = c;
            }
            if (FeedLayout.IsDrawingBank(glyph) && i + 1 < line.Glyphs.Length)
            {
                int tile = (glyph - FeedLayout.DrawingBank) * FeedLayout.Radix + line.Glyphs[++i];
                var dest = Rectangle.Round(new RectangleF(x,centerY-11*scale,FeedLayout.DrawingWidth*scale,22*scale));
                g.DrawImage(_symbols, dest, tile % 32 * 32 + 2, tile / 32 * 64 + 2, 28, 60, GraphicsUnit.Pixel, paint);
                x += FeedLayout.DrawingWidth*scale;
                right = x;
                continue;
            }
            float advance = irc ? FeedLayout.IrcWidth : FeedLayout.Advance(glyph, bold);
            float natural = pixel ? FeedLayout.PixelAdvance(glyph) : 0;
            if (natural > 0) advance = Math.Min(advance,natural);
            if (glyph != 0)
            {
                float widthScale = scale * (line.Monospace ? Math.Min(1,FeedLayout.DrawingWidth / Math.Max(1,advance)) : 1);
                float offset = line.Monospace ? Math.Max(0, (FeedLayout.DrawingWidth - advance) / 2) : 0;
                var rect = Rectangle.Round(new RectangleF(x+offset*scale-1.2f*widthScale,centerY-12.8f*scale,25.6f*widthScale,25.6f*scale));
                if (irc || Theme == ChatTheme.Newsprint)
                {
                    int bank = (irc ? 0 : 16)+(bold ? 8 : 0);
                    g.DrawImage(themeType.Value,rect,glyph%32*32,(bank+glyph/32)*32,32,32,GraphicsUnit.Pixel,paint);
                }
                else if (pixel)
                {
                    if (natural > 0)
                    {
                        float fit = line.Monospace ? Math.Min(FeedLayout.DrawingWidth,natural) : advance;
                        float origin = x+(line.Monospace ? (FeedLayout.DrawingWidth-fit)*.5f : 0);
                        rect = Rectangle.Round(new RectangleF(origin-1.5f*fit/natural,centerY-11.25f,24*fit/natural,24));
                    }
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(_atlas, rect, glyph % 32 * 32, (glyph / 32 + 24 + (bold ? 64 : 0)) * 16, 32, 16, GraphicsUnit.Pixel, paint);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Default;
                }
                else
                {
                    int u = glyph%16*64, v = (glyph/16+(bold ? 16 : 0))*64;
                    if (Theme == ChatTheme.FloatingChat)
                    {
                        foreach (var delta in OutlineOffsets)
                        {
                            var edge = rect;
                            edge.Offset(delta);
                            g.DrawImage(_atlas,edge,u,v,64,64,GraphicsUnit.Pixel,outline);
                        }
                    }
                    g.DrawImage(_atlas,rect,u,v,64,64,GraphicsUnit.Pixel,paint);
                }
            }
            x += (line.Monospace ? FeedLayout.DrawingWidth : advance)*scale;
            if (glyph != 0) right = x;
        }
        foreground.Row = line;
        foreground.Light = LightInk;
        foreground.Theme = Theme;
        if (label && foreground.LabelWidth == 0) foreground.LabelWidth = x-TextOrigin(line,true)+12;
        foreground.CardWidth = Theme == ChatTheme.Bubbles ? Math.Clamp(right + 3,30,238) :
            Math.Clamp(Math.Max(foreground.LabelWidth+24,right-TextOrigin(line,false)+23),78,250-2*Margin);
    }

    private static readonly Point[] OutlineOffsets = [new(-1,0), new(1,0), new(0,-1), new(0,1)];

    private void DrawCard(Graphics g, RectangleF bounds, FeedRow line, float labelWidth)
    {
        byte tint = line.Tint;
        if (Theme is ChatTheme.Nameplates or ChatTheme.MangaBalloons)
        {
            var saved = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Theme == ChatTheme.Nameplates) DrawNameplate(g,bounds,tint,labelWidth);
            else DrawBalloon(g,bounds,(tint & 1) != 0);
            g.Restore(saved);
            return;
        }
        var color = LightInk ? Color.FromArgb(254,254,255) : Color.FromArgb(39,46,57);
        if (Theme == ChatTheme.Bubbles)
        {
            float mix = LightInk ? .045f : .065f;
            int Blend(int channel,int digit) => (int)Math.Round(channel+(digit*51-channel)*mix);
            color = Color.FromArgb(Blend(color.R,tint/36),Blend(color.G,tint/6%6),Blend(color.B,tint%6));
        }
        int radius = Theme == ChatTheme.Bubbles ? 10 : 6;
        using var fill = new SolidBrush(color);
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillRoundedRectangle(fill,bounds,new SizeF(2*radius,2*radius));
        g.Restore(state);
    }

    private static void DrawNameplate(Graphics g, RectangleF bounds, byte tint, float labelWidth)
    {
        var sender = FeedLayout.ColorOf(tint,false);
        int Pastel(int c) => (3*c+255)/4;
        using var tag = new SolidBrush(Color.FromArgb(Pastel(sender.R),Pastel(sender.G),Pastel(sender.B)));
        using var paper = new SolidBrush(Color.FromArgb(52,48,66));
        var card = RectangleF.FromLTRB(bounds.Left+1,bounds.Top+9,bounds.Right-1,bounds.Bottom-1);
        g.FillRoundedRectangle(tag,card,new SizeF(14,14));
        card.Inflate(-1,-1);
        g.FillRoundedRectangle(paper,card,new SizeF(12,12));
        if (labelWidth > 0) g.FillRoundedRectangle(tag,new RectangleF(bounds.Left+10,bounds.Top,labelWidth,18),new SizeF(18,18));
    }

    private static void DrawBalloon(Graphics g, RectangleF bounds, bool right)
    {
        using var ink = new SolidBrush(Color.FromArgb(33,31,36));
        using var paper = new SolidBrush(Color.FromArgb(255,253,249));
        var bubble = RectangleF.FromLTRB(bounds.Left+1,bounds.Top,bounds.Right-1,bounds.Bottom-5);
        float tail = right ? bounds.Right-18 : bounds.Left+18;
        float dir = right ? -1 : 1;
        var shadow = bubble;
        shadow.Offset(dir,1.6f);
        g.FillRoundedRectangle(ink,shadow,new SizeF(24,24));
        g.FillRoundedRectangle(ink,bubble,new SizeF(24,24));
        g.FillPolygon(ink,new PointF[] { new(tail,bubble.Bottom-3),new(tail,bounds.Bottom),new(tail+dir*11,bubble.Bottom-3) });
        bubble.Inflate(-1.3f,-1.3f);
        g.FillRoundedRectangle(paper,bubble,new SizeF(22,22));
        g.FillPolygon(paper,new PointF[] { new(tail+dir,bubble.Bottom-2),new(tail+dir,bounds.Bottom-2),new(tail+dir*8,bubble.Bottom-2) });
    }

    private bool DrawEmote(Graphics g, int slot, RectangleF dest, long now)
    {
        if (slot < 0) return false;
        if (ChatArtwork.IsStream(slot))
        {
            int current = stream.FrameSlot(slot, (int)(now / 320 % 6), out bool moving);
            var image = stream.ImageAt(current);
            if (image != null) g.DrawImage(image, dest, new RectangleF(0,0,image.Width,image.Height), GraphicsUnit.Pixel);
            return moving;
        }
        var catalog = ChatArtwork.Current;
        var source = catalog.IconSource(slot);
        var texture = IconAtlas;
        var animation = catalog.AnimationAt(slot);
        if (animation != null)
        {
            int frame = catalog.AnimationTile(animation.FrameAt(now));
            int columns, pitch=32;
            if (frame >= ChatArtwork.ExtraAtlasFrameOffset)
            {
                frame -= ChatArtwork.ExtraAtlasFrameOffset;
                texture = _extraFrames.Value;
                pitch=catalog.ExtraFrameCell;
                columns = texture.Width / pitch;
            }
            else if (frame >= ChatArtwork.IconAtlasFrameOffset)
            {
                frame -= ChatArtwork.IconAtlasFrameOffset;
                texture = IconAtlas;
                columns = catalog.Columns * 2;
            }
            else { texture=_frames.Value; columns=texture.Width/32; }
            int gutter=(pitch-28)/2;
            source = new RectangleF(frame % columns * pitch + gutter, frame / columns * pitch + gutter, 28, 28);
        }
        g.DrawImage(texture, dest, source, GraphicsUnit.Pixel);
        return animation != null;
    }

    private void DrawPoll(Graphics g, FeedRow[] rows, int first)
    {
        using var track = new SolidBrush(LightInk ? Color.FromArgb(232,230,240) : Color.FromArgb(41,38,48));
        using var fill = new SolidBrush(LightInk ? Color.FromArgb(204,186,245) : Color.FromArgb(82,59,120));
        using var paint = new ImageAttributes();
        void Letter(byte glyph, bool bold, float x, float center, float sx, float sy)
        {
            if (glyph == 0) return;
            var dest = Rectangle.Round(new RectangleF(x-3*sx,center-32*sy,64*sx,64*sy));
            g.DrawImage(_atlas,dest,glyph%16*64,(glyph/16+(bold?16:0))*64,64,64,GraphicsUnit.Pixel,paint);
        }
        for (int i=0;i<rows.Length;i++)
        {
            var row=rows[i];
            int kind=row.Glyphs[26], y=8+(first+i)*22;
            bool header=kind==PollFeed.Header, choice=kind==PollFeed.Choice;
            var color=header ? (LightInk ? Color.FromArgb(87,46,145) : Color.FromArgb(201,168,255)) :
                (LightInk ? Color.FromArgb(33,31,43) : Color.FromArgb(242,240,250));
            paint.SetColorMatrix(new ColorMatrix { Matrix00=color.R/255f, Matrix11=color.G/255f, Matrix22=color.B/255f });
            if (choice)
            {
                var bounds = new RectangleF(4,y+1,242,20);
                const float radius = 4;
                var corners = new SizeF(radius,radius);
                var state = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillRoundedRectangle(row.Tint == 100 ? fill : track,bounds,corners);
                if (row.Tint is > 0 and < 100)
                {
                    float width = bounds.Width*row.Tint/100f;
                    float cap = Math.Min(radius,width/2);
                    if (cap < radius)
                    {
                        using var outline = new GraphicsPath();
                        outline.AddRoundedRectangle(bounds,corners);
                        g.SetClip(outline,CombineMode.Intersect);
                    }
                    g.FillRoundedRectangle(fill,new RectangleF(bounds.X,bounds.Y,width,bounds.Height),new SizeF(cap,cap));
                }
                g.Restore(state);

                const float numberScale = .30f;
                string percent=row.Tint.ToString(System.Globalization.CultureInfo.InvariantCulture)+"%";
                float right=bounds.Right-8;
                for (int c=percent.Length-1;c>=0;c--)
                {
                    byte glyph=(byte)(percent[c]-' ');
                    right-=FeedLayout.Advance(glyph,false)*(numberScale/.4f);
                    Letter(glyph,false,right,y+11,numberScale,numberScale);
                }
            }
            float scale=header ? .82f : row.Glyphs[25]/254f, x=10;
            for (int c=0;c<PollFeed.LabelCells;c++)
            {
                byte glyph=row.Glyphs[c];
                Letter(glyph,!choice,x,y+11,.4f*scale,.328f);
                x+=FeedLayout.Advance(glyph,!choice)*scale;
            }
        }
    }

    private void DrawTrain(Graphics g, HypeTrainStatus train, long now)
    {
        var state = g.Save();
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var cabin = new SolidBrush(Color.FromArgb(54,63,76));
        for (int i = 0; i < TrainSeats.Length; i++)
        {
            var window = new Rectangle(2 + WindowX[i], 30, 16, 16);
            g.FillRectangle(cabin, window);
            int slot = TrainSeats[i];
            if (slot < 0) continue;
            var icon = ChatArtwork.Current.At(slot);
            float scale = 16f / Math.Max(icon.Width, icon.Height);
            float w = icon.Width * scale, h = icon.Height * scale;
            DrawEmote(g,slot,new RectangleF(window.X+(16-w)/2,window.Y+(16-h)/2,w,h),now);
        }
        int tick = (int)(now / 80 % 16);
        g.DrawImage(_trainArt.Value, new Rectangle(2,4,88,64), (tick%2)*88,(tick/2)*64,88,64, GraphicsUnit.Pixel);
        g.DrawImage(_trainArt.Value, new Rectangle(90,20,158,48), 176,(tick%8)*64+16,158,48, GraphicsUnit.Pixel);
        using var track = new SolidBrush(Color.FromArgb(79,79,92));
        using var progress = new SolidBrush(Color.FromArgb(173,122,255));
        g.FillRectangle(track,2,69,246,2);
        g.FillRectangle(progress,2,69,(int)Math.Round(246*train.Progress),2);
        g.Restore(state);
    }

    private void DrawBackdrop(Graphics g, FeedRow line, RectangleF bounds, long now)
    {
        float phase = now % 8000 / 8000f;
        Color Band(double offset, int alpha)
        {
            double angle = (phase + offset) * Math.PI * 2;
            int C(double step) => (int)(158 + 69 * Math.Cos(angle + step));
            return Color.FromArgb(alpha, C(0), C(2.1), C(4.2));
        }
        bool party = line.Background == ChatEffect.EmoteParty;
        bool rainbow = line.Background == ChatEffect.RainbowEclipse;
        Color purple = Color.FromArgb(148,107,230);
        Color left = party ? Color.FromArgb(72,69,101,224) : Color.FromArgb(52,purple);
        Color right = party ? Color.FromArgb(72,225,65,112) : Color.FromArgb(60,purple);
        using var fill = new LinearGradientBrush(bounds, left, right, 0f);
        if (rainbow)
        {
            ColorBlend Gradient(int alpha) => new() {
                Positions = [0f,.25f,.5f,.75f,1f],
                Colors = [Band(0,alpha),Band(.25,alpha),Band(.5,alpha),Band(.75,alpha),Band(1,alpha)]
            };
            var saved = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const float edge = 1.15f;
            using var shape = new GraphicsPath();
            using var inner = new GraphicsPath();
            var inside = bounds;
            inside.Inflate(-edge,-edge);
            if (Theme == ChatTheme.Pixel) { shape.AddRectangle(bounds); inner.AddRectangle(inside); }
            else
            {
                shape.AddRoundedRectangle(bounds,new SizeF(12,12));
                inner.AddRoundedRectangle(inside,new SizeF(12-2*edge,12-2*edge));
            }
            using var paper = new SolidBrush(LightInk ? Color.FromArgb(252,251,255) : Color.FromArgb(29,31,38));
            fill.InterpolationColors = Gradient(255);
            g.FillPath(fill,shape);
            g.FillPath(paper,inner);
            fill.InterpolationColors = Gradient(LightInk ? 15 : 12);
            g.FillPath(fill,inner);
            g.Restore(saved);
            return;
        }
        g.FillRectangle(fill, bounds);
        var state = g.Save();
        g.SetClip(bounds, CombineMode.Intersect);
        if (party && ChatArtwork.IsBank(line.Glyphs[FeedRow.EffectCells]))
        {
            int slot = ChatArtwork.Decode(line.Glyphs[FeedRow.EffectCells],line.Glyphs[FeedRow.EffectCells+1]);
            var texture=ChatArtwork.IsStream(slot)?stream.ImageAt(slot):IconAtlas;
            var source = ChatArtwork.IsStream(slot) ? new RectangleF(0, 0, texture?.Width ?? 0, texture?.Height ?? 0) : ChatArtwork.Current.IconSource(slot);
            for (int i = 0; i < 6; i++)
            {
                float x = 4 + (i*49 + phase*245) % 254 - 12;
                float offset = (float)((phase*3 + i*.37) % 1) * 44;
                float start = MathF.Floor((bounds.Top-offset-13)/44)*44+offset;
                for (float y = start; y < bounds.Bottom; y += 44)
                    if(texture!=null) g.DrawImage(texture, new RectangleF(x,y,13,13),source,GraphicsUnit.Pixel);
            }
            using var wash = new SolidBrush(Color.FromArgb(100, LightInk ? Color.White : Color.Black));
            g.FillRectangle(wash,bounds);
        }
        else if (line.Background == ChatEffect.CosmicAbyss)
        {
            using var glow = new SolidBrush(Color.FromArgb(58,166,68,227));
            for (int i=0;i<4;i++)
            {
                float offset = (float)Math.Sin((phase+i)*6.28)*15;
                float start = MathF.Floor((bounds.Top-offset-54)/88)*88+offset;
                for (float y = start; y < bounds.Bottom; y += 88)
                    g.FillEllipse(glow, (i*70+phase*280)%280-42,y,65,54);
            }
        }
        using var rail = new SolidBrush(Color.FromArgb(180, party ? left : purple));
        g.FillRectangle(rail, bounds.Left, bounds.Top, 2, bounds.Height);
        g.Restore(state);
    }
    public void Dispose()
    {
        animationClock.Stop();
        foreach (var foreground in foregrounds) foreground?.Pixels.Dispose();
        surface.Dispose();
        pixelStream.Dispose();
        _atlas.Dispose();
        if (themeType.IsValueCreated) themeType.Value.Dispose();
        IconAtlas.Dispose();
        if(_frames.IsValueCreated) _frames.Value.Dispose();
        if(_extraFrames.IsValueCreated) _extraFrames.Value.Dispose();
        if (_trainArt.IsValueCreated) _trainArt.Value.Dispose();
        _symbols.Dispose();
    }
}
