using System.Drawing;

namespace ChatAvi;

internal sealed partial class FeedPreview
{
    private SupportBurst celebration;
    private long started;
    private int celebrationSlot = -1;
    internal void Celebrate(SupportBurst kind, int slot = -1)
    {
        celebration = kind;
        celebrationSlot = slot;
        started = Environment.TickCount64;
        Invalidate();
    }

    private bool DrawCelebration(Graphics g,long now)
    {
        float t = (now-started)*.001f;
        if (celebrationSlot<0 || celebration==SupportBurst.None || t>=1.9f) return false;
        int count = celebration==SupportBurst.Bundle ? 32 : (int)celebration<=5 ? 10+(int)celebration*4 : 20;
        for(int i=0;i<count;i++)
        {
            float age=t-.056f*(i%6);
            if(age<0)continue;
            float y=397-(378+(i*171+43)%217)*age+300*age*age;
            float size=(((int)celebration<=5?6:4)+.48f*(i%6))*Math.Clamp(Math.Min(age*8,(1.6f-age)*4),0,1)*Math.Clamp((452-y)*.04f,0,1);
            if (size < .3f) continue;
            float inset = size + Math.Max(0,Margin-4) * .5f + ((i*31+31)%89)*.05f*age*(1.6f-age);
            float x = i%2==0 ? FeedLayout.Width-inset : inset;
            var state = g.Save();
            g.TranslateTransform(x,y);
            float z = (i*71%47)/47f;
            g.RotateTransform((i%2==0 ? 1 : -1)*31.5f*MathF.Sin(i*3.1f+age*(2+z*2)));
            DrawEmote(g,celebrationSlot,new RectangleF(-size,-size,2*size,2*size),now);
            g.Restore(state);
        }
        return true;
    }
}
