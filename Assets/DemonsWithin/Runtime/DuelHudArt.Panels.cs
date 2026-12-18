using UnityEngine;
using static UnityEngine.Mathf;

namespace DemonsWithin
{
    internal sealed partial class DuelHudArt
    {
        // Trace the exact style colour from the player's crest to its reflection.
        // The ray follows the empty margin under the bars, away from both HP fills.
        private void Reflection()
        {
            if (Fill <= 0 || Fill >= 1) return;
            float head = Fill * 1.72f;
            float intensity = Clamp01((1f-Fill)*3.4f);
            for (int side = 0; side < 2; ++side)
            {
                float local = head - side*.48f;
                if (local < 0 || local > 1.22f) continue;
                float x = side==0 ? 74 : 1526;
                float t = Clamp01((local-side*.39f)*1.36f);
                var color = Color.Lerp(Accent,side==0 ? Jade : Rose,.24f);
                var c = new Vector2(x,54);
                if (t>0 && t<1)
                {
                    float energy=Sin(t*PI);
                    Disc(c,64,59,Alpha(color,energy*.24f),Alpha(color,0),24);
                    Ring(c,39+t*13,2.5f,Alpha(color,energy*.83f),t*188,224,true);
                    Ring(c,39+t*13,1.4f,Alpha(Ivory,energy*.72f),202+t*188,134,true);
                    for(int j=0;j<3;j++) Star(c+Unit(120*j+t*77)*(39+t*13),4.8f*energy,color);
                }
                float q = local*2f;
                if (q>1.65f) continue;
                Vector2 Pos(float u) => new(Lerp(side==0 ? 91:872,side==0 ? 728:1509,u),
                    89+Sin(PI*u)*4f);
                for (int j=0;j<16;j++)
                {
                    float a=Clamp01(q-.036f*j),b=Clamp01(q-.036f*(j+1));
                    if (a<=b) continue;
                    float f=(1-j/16f);
                    var at=Pos(a);
                    var behind=Pos(b);
                    Edge(at,behind,12*f,Alpha(color,.22f*f*intensity),Alpha(color,.14f*f*intensity));
                    Edge(at,behind,3.1f*f,Alpha(Ivory,f*intensity),Alpha(color,f*f*intensity));
                    if (j%4==2)
                        Gem(at+new Vector2(-5,4+(j%8)),4*f,2*f,Alpha(color,f));
                }
                if (q<1) Star(Pos(q),9.5f,color);
            }
        }

        private void Reading()
        {
            float w=area.width, h=area.height;
            // A clipped, translucent lacquer backing. The three stations on the
            // vertical line brighten independently as their actual text changes.
            Color a=Alpha(Ink,.84f), b=Alpha(Night,.92f);
            Q(new(21,0),new(w,0),new(w,h-19),new(0,h-19),a,b,b,a);
            Q(new(0,h-19),new(w,h-19),new(w-19,h),new(0,h),a,b,b,a);
            Fade(21,0,w-21,52,Alpha(Rose,.105f),Alpha(Rose,0),false);
            Line(new(2,h-18),new(23,2),1.1f,Alpha(Gold,.28f));
            Edge(new(21,0),new(w,0),1.8f,Gold,Alpha(Gold,.08f));
            Line(new(0,h-2),new(76,h-2),1.5f,Alpha(Gold,.52f));
            Line(new(w-18,h-2),new(w-2,h-18),1.7f,Gold);
            Vector2 stone = new(42,26);
            Ring(stone,10,1,Gold,187,166);
            Ring(stone,10,1,Gold,8,150);
            Ring(stone,7.3f,3.7f,Rose,45,223,true);
            Gem(stone+new Vector2(3,-1),2,4,Ivory);
            Line(new(23,54),new(w-13,54),1.2f,Alpha(Ivory,.19f));
            float fx = 23 + (w-36)*Fill;
            Edge(new(23,54),new(fx,54),2,Alpha(Gold,.15f),Gold);
            if(Fill>.025f) Star(new(fx,54),3.2f,Gold);
            var rail = Alpha(Gold,.40f);
            Line(new(36,89),new(36,245),1,rail);
            for (int i=0;i<3;i++)
            {
                float y=66+i*78;
                var tint = i==0 ? Jade : i==1 ? Gold : Rose;
                Vector2 c=new(36,y+17);
                float lamp = Lamps[i];
                if(lamp>.02f)
                {
                    Disc(c,26,27,Alpha(tint,lamp*.4f),Alpha(tint,0),16);
                    Fade(49,y,230,34,Alpha(tint,lamp*.15f),Alpha(tint,0f));
                }
                Gem(c,12,12,Alpha(tint,.55f));
                Gem(c,10.5f,10.5f,Night);
                if(i==0)
                {
                    Ring(c+new Vector2(0,4),7,1.45f,tint,209,122,true);
                    Ring(c-new Vector2(0,4),7,1.45f,tint,29,122,true);
                    Disc(c,2.5f,2.5f,tint,tint,8);
                }
                else if(i==1)
                {
                    Gem(c,4.2f,6.4f,tint);
                    Gem(c,2,3.2f,Night);
                }
                else
                {
                    Point(c+new Vector2(-3,4),c+new Vector2(5,-5),4.2f,tint,Ivory);
                    Line(c+new Vector2(-5,1),c+new Vector2(-1,5),1.8f,tint);
                }
                if (i<2) Edge(new(52,y+69),new(w-12,y+69),1.1f,Alpha(Ivory,.23f),Alpha(Ivory,.02f));
            }
            Fade(1,h-45,w-2,28,Alpha(Night,.76f),Alpha(Night,0),true);
            Edge(new(17,h-45),new(w-20,h-45),1.1f,Alpha(Gold,.37f),Alpha(Gold,.08f));
            var state = new Vector2(33,h-22);
            Disc(state,10,10,Alpha(Accent,.42f),Alpha(Accent,0),12);
            Gem(state,3.8f,4.6f,Accent);
            if (Heat>0) Ring(state,8.2f,1.6f,Accent,Clock*140,200,true);
        }

        private void Prompt()
        {
            float w=area.width,h=area.height;
            Color baseTint = Alpha(Night,.91f);
            float shoulder=Min(74f,w*.22f);
            Fade(0,0,shoulder,h,Alpha(Night,0),baseTint);
            Rect(shoulder,0,w-shoulder*2,h,baseTint);
            Fade(w-shoulder,0,shoulder,h,baseTint,Alpha(Night,0));
            for(int i=0;i<2;i++)
            {
                float y=i*(h-1);
                Edge(new(4,y),new(w*.5f,y),1.4f,Alpha(Accent,0),Alpha(Accent,.93f));
                Edge(new(w*.5f,y),new(w-4,y),1.4f,Alpha(Accent,.93f),Alpha(Accent,0));
            }
            Gem(new(31,h*.5f),3.3f,5.2f,Accent);
            Gem(new(w-31,h*.5f),3.3f,5.2f,Accent);
            if (Fill>0)
            {
                float x=56+(w-112)*Fill;
                Line(new(56,h-3),new(x,h-3),3,Accent);
                Star(new(x,h-3),4,Accent);
            }
        }

        private void StringCounter()
        {
            var c = new Vector2(77,75);
            Disc(new(93,80),130,87,Alpha(Night,.9f),Alpha(Night,0),28);
            float angle = -134+Clock*8;
            Ring(c,56,1,Alpha(Accent,.44f),angle,240);
            Ring(c,60,2,Gold,angle-18,70,true);
            Ring(c,58,7,Alpha(Accent,.35f),angle+150,138,true);
            Point(new(15,117),new(277,79),4,Accent,Alpha(Gold,0f));
            Point(new(21,124),new(169,101),1.4f,Gold,Alpha(Gold,0f));
            Fade(27,126,199,27,Alpha(Night,.85f),Alpha(Night,0f));
            if (Pulse>.01f)
            {
                float r=60+(1-Pulse)*24;
                Ring(c,r,Pulse*3,Alpha(Accent,Pulse),angle-20,230,true);
                for(int j=0;j<6;j++)
                {
                    var v=Unit(199+j*23);
                    Point(c+v*r,c+v*(r+17f),2.8f,Alpha(Gold,Pulse),Alpha(Gold,0));
                }
                Star(new(118,38),Pulse*12,Gold);
            }
            for(int j=0;j<Min(8,Form);j++) Gem(new(148+j*12,91f-j*1.75f),3.3f,3.3f,j==Form-1?Ivory:Accent);
        }

        private void Report()
        {
            float w=area.width,h=area.height;
            Color a=Alpha(Night,.94f), b=Alpha(Ink,.98f);
            float r=24;
            Q(new(r,0), new(w,0), new(w-1,h-r), new(0,h-r),a,b,b,a);
            Q(new(0,h-r),new(w-1,h-r),new(w-1-r,h),new(0,h),a,b,b,a);
            Fade(r,1,w-r,108,Alpha(Accent,.16f),Alpha(Accent,0),true);
            Line(new(r,1),new(w,1),2.4f,Gold);
            Line(new(r+4,6),new(w-8,6),1f,Alpha(Gold,.46f));
            Edge(new(r+1,5),new(1,h-r),1.3f,Alpha(Gold,.47f),Alpha(Gold,.09f));
            Edge(new(4,h-1),new(w-r,h-1),1.4f,Alpha(Gold,.06f),Gold);
            Line(new(w-r,h-1),new(w-1,h-r),2.3f,Gold);
            var c=new Vector2(w-76,61);
            Disc(c,41,41,Alpha(Accent,.29f),Alpha(Accent,0));
            Ring(c,36,1.2f,Gold,23,136);
            Ring(c,36,1.2f,Gold,203,136);
            Ring(c,31,1.2f,Alpha(Accent,.72f));
            Ring(c,27,9f,Alpha(Accent,.57f),-22,232,true);
            for(int i=0;i<4;i++) Gem(c+Unit(90*i)*36,2.1f,4,Gold);
            for(int j=0;j<4;j++)
                Edge(new(43,146+j*42),new(w-39,146+j*42),1,Alpha(Ivory,.25f),Alpha(Ivory,.03f));
            Fade(29,288,w-62,66,Alpha(Accent,.14f),Alpha(Accent,.012f));
            Line(new(30,288),new(30,354),2.4f,Accent);
            Edge(new(30,h-62),new(w-22,h-62),1.2f,Alpha(Gold,.60f),Alpha(Gold,.14f));
            if (Pulse>0)
            {
                float x=Lerp(28,w,Pulse);
                Star(new(x,1),10*Sin(Pulse*PI),Gold);
            }
        }

        private void Rule()
        {
            float w=area.width;
            float y=area.height*.5f;
            for(int sign=-1;sign<=1;sign+=2)
            {
                Edge(new(w*.5f+11*sign,y),new(w*.5f+w*.5f*sign,y),1.4f,Accent,Alpha(Accent,0f));
                Gem(new(w*.5f+17*sign,y),2.5f,2.5f,Accent);
            }
            Gem(new(w*.5f,y),6,4,Accent);
        }

        private void Seal()
        {
            var c = area.size*.5f;
            float r=Min(area.width,area.height)*.42f;
            Disc(c,r*1.36f,r*1.27f,Alpha(Night,.50f),Alpha(Night,0));
            Ring(c,r,1.7f,Alpha(Gold,.61f),-80+Clock*12,270,true);
            Ring(c,r-6,1,Alpha(Gold,.42f),-50-Clock*7,260);
            Ring(c,r-12,11,Alpha(Accent,.61f),42+Clock*16,199,true);
            Ring(c,r+6,2,Alpha(Accent,.50f),-70,144,true);
            Ring(c,r*.71f,3,Alpha(Accent,.55f),61,116,true);
            for(int j=0;j<36;j++)
            {
                var d=Unit(10*j+Clock*6);
                if (j%6 == 0) Gem(c+d*(r+1),3.6f,5,Gold);
                else Line(c+d*(r+4),c+d*(r+6+j%2*3),1.2f,Alpha(Gold,.57f));
            }
            for(int i=-1;i<=1;i+=2)
            {
                var d=Vector2.right*i;
                Point(c+d*(r*.86f),c+d*r*2.95f,2.8f,Gold,Alpha(Gold,0));
                Gem(c+d*r*1.34f,4,5,Gold);
                Gem(c+d*r*1.45f,2,3,Gold);
            }
        }

        private void Field()
        {
            float w=area.width,h=area.height;
            Vector2 c=area.size*.5f;
            float weight=Clamp01(.26f+Heat*.6f+Pulse*.45f);
            Color edge = Color.Lerp(Night,Accent,Clamp01(Heat*.75f+Pulse*.92f));
            Vector2 Perimeter(float angle)
            {
                var dir=Unit(angle);
                float reach=Max(Abs(dir.x),Abs(dir.y));
                return new Vector2(dir.x*w,dir.y*h)*(.5f/reach);
            }
            var prev=Perimeter(0);
            for(int k=1;k<=48;k++)
            {
                var d=Perimeter(k*7.5f);
                var a=Alpha(edge,weight*Lerp(.6f,1,Abs(d.y/h)*2f));
                var b=Alpha(edge,0);
                Q(c+prev,c+d,c+d*.56f,c+prev*.56f,a,a,b,b);
                prev=d;
            }
            if(Fill>.01f)
            {
                float bar=Fill*h*.046f;
                Rect(0,0,w,bar,Night);
                Rect(0,h-bar,w,bar,Night);
                Fade(0,bar,w,64,Alpha(Night,Fill*.34f),Alpha(Night,0),true);
                Fade(0,h-bar-64,w,64,Alpha(Night,0),Alpha(Night,Fill*.34f),true);
            }
        }
    }
}
