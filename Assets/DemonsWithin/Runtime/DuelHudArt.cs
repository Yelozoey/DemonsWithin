using UnityEngine;
using UnityEngine.UI;
using static UnityEngine.Mathf;

namespace DemonsWithin
{
    // Small, resolution-independent illustrations for the duel canvas. Coordinates
    // are measured down from the top left in the same units as the type layout.
    [DisallowMultipleComponent]
    internal sealed partial class DuelHudArt : MaskableGraphic
    {
        internal enum Figure { Shade, Vitals, Dial, Reading, Prompt, String, Report, Seal, Field, Rule, Reflection,
            MenuPage, Choice, Orbit, MenuFoot, Divide, Wipe, Compare, FilmControl }
        internal Figure Design;
        internal bool Mirror;
        internal int Form;
        internal Color Accent = Ivory;
        internal float Fill, Echo, Pressure, Pulse, Clock, Heat;
        internal Vector3 Lamps;
        private VertexHelper pen;
        private Rect area;
        private static readonly Color Night = new(.025f,.026f,.061f);
        private static readonly Color Ink = new(.073f,.058f,.112f);
        private static readonly Color Bronze = new(.65f,.46f,.26f);
        internal static readonly Color Ivory = new(1f,.963f,.877f);
        internal static readonly Color Gold = new(1f,.805f,.506f);
        internal static readonly Color Jade = new(.38f,.94f,.89f);
        internal static readonly Color Rose = new(1f,.396f,.535f);
        internal static Color Tone(int i) => i switch
        {
            0 => new Color(1f,.693f,.264f), 1 => new Color(.35f,.845f,1f),
            2 => new Color(.798f,.59f,1f), 3 => new Color(.39f,1f,.701f), _ => Gold
        };
        internal static Color Alpha(Color c, float value)
        {
            c.a *= Clamp01(value);
            return c;
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            area = rectTransform.rect;
            if (area.width <= 0 || area.height <= 0) return;
            pen = vh;
            switch (Design)
            {
                case Figure.Shade: Shade(); break;
                case Figure.Vitals: Vitals(); break;
                case Figure.Dial: Dial(); break;
                case Figure.Reading: Reading(); break;
                case Figure.Prompt: Prompt(); break;
                case Figure.String: StringCounter(); break;
                case Figure.Report: Report(); break;
                case Figure.Seal: Seal(); break;
                case Figure.Field: Field(); break;
                case Figure.Rule: Rule(); break;
                case Figure.Reflection: Reflection(); break;
                case Figure.Compare: Compare(); break;
                case Figure.FilmControl: FilmControl(); break;
                case Figure.MenuPage: MenuPage(); break;
                case Figure.Choice: Choice(); break;
                case Figure.Orbit: Orbit(); break;
                case Figure.MenuFoot: MenuFoot(); break;
                case Figure.Divide: Divide(); break;
                case Figure.Wipe: Wipe(); break;
            }
            pen = null;
        }

        private void P(Vector2 xy, Color c) =>
            pen.AddVert(new Vector3(area.xMin + xy.x, area.yMax - xy.y, 0), c * color, Vector2.zero);

        private void Tri(Vector2 a, Vector2 b, Vector2 c, Color col) => Tri(a,b,c,col,col,col);
        private void Tri(Vector2 a, Vector2 b, Vector2 c, Color x, Color y, Color z)
        {
            int i = pen.currentVertCount;
            P(a,x); P(b,y); P(c,z);
            pen.AddTriangle(i,i+1,i+2);
        }

        private void Q(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color col) => Q(a,b,c,d,col,col,col,col);
        private void Q(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color aColor, Color bColor, Color cColor, Color dColor)
        {
            int i = pen.currentVertCount;
            P(a, aColor); P(b, bColor); P(c, cColor); P(d, dColor);
            pen.AddTriangle(i,i+1,i+2);
            pen.AddTriangle(i+2,i+3,i);
        }

        private void Rect(float x, float y, float w, float h, Color col) =>
            Q(new(x,y), new(x+w,y), new(x+w,y+h), new(x,y+h), col);
        private void Fade(float x, float y, float w, float h, Color a, Color b, bool vertical = false)
        {
            Q(new(x,y), new(x+w,y), new(x+w,y+h), new(x,y+h), a,vertical?a:b,b,vertical?b:a);
        }
        private void Edge(Vector2 a, Vector2 b, float thickness, Color colorA, Color colorB)
        {
            var v = (b-a).normalized;
            var d = new Vector2(-v.y,v.x) * (.5f * thickness);
            Q(a-d,b-d,b+d,a+d,colorA,colorB,colorB,colorA);
        }
        private void Line(Vector2 a, Vector2 b, float w, Color c) => Edge(a,b,w,c,c);
        private void Point(Vector2 a, Vector2 b, float w, Color c, Color end)
        {
            var v = (b-a).normalized;
            var d = new Vector2(-v.y,v.x) * (.5f * w);
            Tri(a-d,b,a+d,c,end,c);
        }
        private void Gem(Vector2 c, float x, float y, Color col)
        {
            var a = c + new Vector2(0,-y);
            var b = c + new Vector2(x,0);
            var d = c + new Vector2(0,y);
            Q(a,b,d,c-new Vector2(x,0),col,Color.Lerp(col,Ivory,.32f),col,col);
        }

        private static Vector2 Unit(float angle) =>
            new(Cos(angle * Deg2Rad),Sin(angle * Deg2Rad));

        private void Ring(Vector2 c, float r, float weight, Color tint, float from = 0f,
            float span = 360f, bool taper = false)
        {
            if (Abs(span) < .04f) return;
            int count = Clamp(CeilToInt(Abs(span)*Sqrt(r+3f)/35f),3,96);
            Vector2 last = Unit(from);
            int index = pen.currentVertCount;
            for (int i=0;i<=count;i++)
            {
                float t = i/(float)count;
                Vector2 v = i==0 ? last : Unit(from + span*t);
                float w = taper ? weight * (.06f + .94f*Sin(PI*t)) : weight;
                P(c + v*r, tint);
                P(c + v*(r-w), tint);
                if (i==0) continue;
                pen.AddTriangle(index,index+2,index+3);
                pen.AddTriangle(index,index+3,index+1);
                index += 2;
            }
        }

        private void Disc(Vector2 c, float rx, float ry, Color center, Color rim, int sides = 32)
        {
            int i = pen.currentVertCount;
            P(c,center);
            for (int k = 0; k <= sides; k++)
            {
                var d = Unit(k*360f/sides);
                P(c + new Vector2(rx*d.x,ry*d.y),rim);
                if (k > 0) pen.AddTriangle(i,i+k,i+k+1);
            }
        }
        private void Star(Vector2 p, float radius, Color tone)
        {
            Disc(p,radius*1.7f,radius*1.45f,Alpha(tone,.43f),Alpha(tone,0),14);
            Gem(p,radius*.19f,radius,tone);
            Gem(p,radius*1.45f,radius*.14f,tone);
            Gem(p,radius*.23f,radius*.23f,Ivory);
        }

        private void Shade()
        {
            float w = area.width;
            Fade(0,0,w,62,Alpha(Night,.84f),Alpha(Night,.45f),true);
            Fade(0,62,w,64,Alpha(Night,.45f),Alpha(Night,0),true);
            Fade(0,0,w,.95f,Alpha(Bronze,.03f),Alpha(Gold,.36f));
        }

        // The four motifs share the same colours as the world-space brush strokes.
        private void Crest(Vector2 c, int style, Color tone, float a)
        {
            var gold = Alpha(Gold,.72f);
            Disc(c,36,36,Ink,Night,8);
            Ring(c,37,1.35f,gold,18,144);
            Ring(c,37,1.35f,gold,198,144);
            Ring(c,32,1.6f,Alpha(tone,.52f));
            Ring(c,32,2.2f,tone,a,67,true);
            Ring(c,32,2.2f,tone,a+180,67,true);
            Disc(c,32,32,Alpha(tone,.225f),Alpha(tone,0f));
            for (int k=0;k<4;k++) Gem(c+Unit(90*k)*36, k%2==0?4:2,k%2==0?2:4,Gold);
            Vector2 V(float x,float y) => c+new Vector2(x,y);
            if (style == 0) // Four knuckles and a wrapped wrist.
            {
                for(int j=0;j<4;j++)
                {
                    float x=j*8-15, y=-14-3*Sin(PI*j/3);
                    Q(V(x,y),V(x+6.5f,y-1),V(x+7.5f,-3),V(x+1,-2),j==1?Ivory:tone);
                }
                Q(V(-16,0),V(15,-1),V(8,11),V(-10,13),tone);
                Q(V(-20,1),V(-14,-6),V(0,-2),V(-9,6),Ivory);
                Q(V(-10,15),V(8,13),V(7,17),V(-9,20),Gold);
            }
            else if(style == 1) // A swift split point.
            {
                Tri(V(-17,-2),V(15,-21),V(1,0),Ivory);
                Q(V(-9,-2),V(16,-6),V(-10,22),V(-4,5),tone);
                Point(V(4,11),V(23,-10),3,tone,Ivory);
                Point(V(-17,-9),V(1,-20),2.8f,tone,Ivory);
            }
            else if(style == 2)
            {
                for(int k=0;k<3;k++)
                {
                    float f=k*120f-42;
                    Ring(c+Unit(f)*5.5f,15,5,tone,f-53,167,true);
                    Tri(c+Unit(f-4)*4,c+Unit(f+36)*13,c+Unit(f+90)*23,
                        Alpha(tone,.35f),tone,Ivory);
                }
                Gem(c,4,7,Ivory);
            }
            else
            {
                for(int k=0;k<3;k++)
                {
                    float y=-7+k*7;
                    Tri(V(-22,y+6),V(12-k*2,y-5),V(18-k*5,y+2),tone,k==0?Ivory:tone,tone);
                    Point(V(10-k*3,y),V(21-k*4,y-11),5,tone,Ivory);
                }
            }
            if(Pulse>0) Ring(c,36+12*(1-Pulse),2f,Alpha(tone,Pulse*.86f));
        }

        private void Vitals()
        {
            // Both sides use identical geometry. Text is positioned separately.
            float w = area.width;
            float X(float x) => Mirror ? w-x : x;
            Vector2 At(float x,float y) => new(X(x),y);
            Color tint = Accent;
            Color edge = Color.Lerp(tint, Ivory, .50f);
            Color baseTone = Color.Lerp(Ink,tint,.37f);
            void Strip(float start, float end, float y, float h, Color light, Color dark)
            {
                float l = 72+Start(start), r = 72+Start(end);
                float Start(float value) => (w-88)*Clamp01(value);
                if (r-l < .15f) return;
                Q(At(l,y),At(r,y),At(r-h*.63f,y+h),At(l-h*.63f,y+h),light,light,dark,dark);
            }
            float end = w-16;
            Edge(At(52,42),At(end+8,42),1.1f,Alpha(Gold,.08f),Alpha(Gold,.70f));
            Strip(0,1,44,19,Night,Ink);
            Strip(0,1,47,13,new Color(.28f,.207f,.28f),new Color(.135f,.122f,.201f));
            Strip(0,Echo,47,13,Ivory,Color.Lerp(Gold,Rose,.30f));
            if(Fill>0)
            {
                Strip(0,Fill,47,13,Color.Lerp(tint,Ivory,.32f),Color.Lerp(tint,baseTone,.62f));
                Strip(0,Fill,47,2.6f,edge,tint);
                Strip(0,Fill,58,1.6f,Alpha(tint,.29f),tint);
                float x=72+(w-88)*Fill;
                Line(At(x,47),At(x-8,60),2.3f,Ivory);
                Disc(At(x-4,54),15+Pulse*24,16,Alpha(tint,.33f+.5f*Pulse),Alpha(tint,0f),12);
            }
            for(int i=1;i<6;i++)
            {
                float x=72+(w-88)*i/6f;
                Line(At(x,46),At(x-9,61),1.5f,Alpha(Night,.72f));
                Line(At(x+.8f,47),At(x-8f,60),.6f,Alpha(Ivory,.41f));
            }
            Line(At(end+4,45),At(end-8,63),2f,Gold);
            Line(At(end+11,45),At(end-1,63),1f,Alpha(Gold,.65f));
            Edge(At(66,64),At(end-8,64),1f,Alpha(tint,.18f),Alpha(tint,.7f));
            float guardEnd = Lerp(89,end-27,Pressure);
            Color posture = Color.Lerp(Gold,Rose,Mathf.InverseLerp(.67f,1,Pressure));
            Line(At(82,72),At(end-23,72),5f,Alpha(Night,.90f));
            Line(At(82,72),At(end-23,72),2,Alpha(Ivory,.25f));
            Line(At(82,72),At(guardEnd,72),3,posture);
            Gem(At(guardEnd,72),4,3,posture);
            if (Pressure>.62f) Disc(At(guardEnd,72),29,10,Alpha(posture,.46f),Alpha(posture,0));
            if (Heat > .01f)
                Edge(At(80,38),At(end,38),2,Alpha(Rose,Heat),Alpha(Rose,0));
            Crest(At(36,48),Form,Tone(Form),Clock*14f);
        }

        private void Dial()
        {
            Vector2 c = new(area.width*.5f,50f);
            Disc(c,59,47,Alpha(Night,.97f),Alpha(Night,.85f),12);
            Ring(c,45,1.15f,Alpha(Gold,.68f),22,136);
            Ring(c,45,1.15f,Alpha(Gold,.68f),202,136);
            Ring(c,40,1.5f,Alpha(Gold,.28f));
            Ring(c,40,2.2f,Gold,-90,360*Fill);
            for(int i=0;i<12;i++)
            {
                var d=Unit(i*30);
                Line(c+d*43,c+d*(i%3==0?49:46),1.4f,Gold);
            }
            for(int sign=-1;sign<=1;sign+=2)
            {
                Edge(c+new Vector2(49*sign,-5),c+new Vector2(81*sign,-5),1.5f,Gold,Alpha(Gold,.15f));
                Gem(c+Vector2.right*(51*sign),4,5,Gold);
                Point(c+new Vector2(sign*48,6),c+new Vector2(sign*73,6),2.4f,Gold,Alpha(Gold,.3f));
            }
            Gem(c+Vector2.down*45,4,6,Gold);
            Star(c+Unit(-90+360*Fill)*40,3.4f,Gold);
            if(Pulse>.01f) Ring(c,46+(1-Pulse)*7,1.8f,Alpha(Accent,Pulse));
        }
    }
}
