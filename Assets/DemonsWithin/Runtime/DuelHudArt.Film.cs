using UnityEngine;
using static UnityEngine.Mathf;

namespace DemonsWithin
{
    internal sealed partial class DuelHudArt
    {
        internal Vector2[] ContactMarkers;
        private void Compare()
        {
            var mid=area.width*.5f;
            float top=area.height*.5f-450f;
            // The timing markers stay at their original positions while the
            // shorter presentation holds on its final pose.
            var edge=Alpha(Gold,.61f);
            var clear=Alpha(Night,0f);
            Fade(0,0,area.width,top+204,Alpha(Night,.92f),clear,true);
            Fade(0,area.height-(top+238),area.width,top+238,clear,Night,true);
            Fade(0,0,area.width,top+111,Alpha(Ink,.80f),clear,true);
            Rect(0,0,area.width,Max(4,top),Night);
            Rect(0,area.height-Max(4,top),area.width,Max(4,top),Night);
            var center=new Vector2(mid,top+70);
            Edge(center-new Vector2(620,0),center-new Vector2(145,0),1f,Alpha(Gold,0),edge);
            Edge(center+new Vector2(620,0),center+new Vector2(145,0),1f,Alpha(Gold,0),edge);
            for (int dir=-1;dir<=1;dir+=2)
            {
                var side=dir<0?Jade:Rose;
                var tip=center+Vector2.right*dir*144f;
                Gem(tip,7,5,Gold);
                Gem(tip+Vector2.right*dir*14f,3,2,Gold);
                var q=center+new Vector2(dir*385,0);
                Edge(q-Vector2.right*170,q,1.4f,Alpha(side,0),side);
                Edge(q+Vector2.right*170,q,1.4f,Alpha(side,0),side);
                float glow=dir<0?Pulse:Heat;
                if (glow>.01f)
                {
                    Disc(q,218,48,Alpha(side,glow*.27f),Alpha(side,0));
                    Star(q+Vector2.right*dir*158,17*glow,side);
                }
            }
            Color line=Alpha(Gold,.53f);
            Edge(new Vector2(mid,top+130),new Vector2(mid,top+321),1f,line,Alpha(Gold,0));
            Edge(new Vector2(mid,top+686),new Vector2(mid,top+524),1f,line,Alpha(Gold,0));
            Gem(new Vector2(mid,top+137),3,8,edge);
            Gem(new Vector2(mid,top+678),3,8,edge);
            float y=top+744;
            if(Form>=0) Crest(new Vector2(mid,y-34),Form,Accent,Clock*38f);
            else
            {
                Ring(new Vector2(mid,y-34),23,1,edge);
                Star(new Vector2(mid,y-34),21,Gold);
            }
            float x0=mid-670, w=1340;
            float x=x0+Fill*w;
            y+=40;
            Fade(0,y-48,area.width,52,clear,Alpha(Ink,.68f),true);
            Fade(0,y+4,area.width,top+110,Alpha(Ink,.75f),Night,true);
            for(int i=0;i<=80;i++)
            {
                float mark=x0+i*w/80f;
                float h=i%10==0?22:i%4==0?13:7;
                Rect(mark-.57f,y-h*.5f,1.14f,h,Alpha(Gold,i%10==0?.7f:.24f));
            }
            Rect(x0,y-1.5f,w,3f,Alpha(Bronze,.65f));
            Fade(x0,y-1.5f,Fill*w,3,Accent,Ivory);
            if (ContactMarkers!=null && Lamps.z>0f)
            {
                foreach(var pair in ContactMarkers)
                {
                    if (pair.x>=0) Cue(x0+pair.x/Lamps.z*w,-1,Jade);
                    if (pair.y>=0) Cue(x0+pair.y/Lamps.z*w,1,Rose);
                }
            }
            else
            {
                if (Lamps.x>=0) Cue(x0+Lamps.x*w,-1,Jade);
                if (Lamps.y>=0) Cue(x0+Lamps.y*w,1,Rose);
            }
            Rect(x-1,y-21,2,42,Ivory);
            Disc(new Vector2(x,y),28,24,Alpha(Accent,.35f),Alpha(Accent,0));
            Gem(new Vector2(x,y),6,9,Ivory);
            void Cue(float at, int side, Color color)
            {
                Rect(at-1f,side<0?y-16:y,2,16,color);
                Gem(new Vector2(at,y+side*16),4,6,color);
            }
        }

        private void FilmControl()
        {
            var w=area.width;
            var h=area.height;
            var glow=Alpha(Accent,.06f+.16f*Pulse+.22f*Fill);
            var rim=Alpha(Accent,.25f+.34f*Fill+.36f*Pulse);
            var a=new Vector2(0,8); var b=new Vector2(8,0);
            var c=new Vector2(w-8,h); var d=new Vector2(w,h-8);
            Q(a,b,new Vector2(w,0),new Vector2(w,8),glow);
            Rect(0,8,w,h-16,glow);
            Q(new Vector2(0,h-8),d,c,new Vector2(0,h),glow);
            Line(a,b,1.5f,rim); Line(c,d,1.5f,rim);
            Line(b,new Vector2(w,0),1f,rim);
            Line(new Vector2(0,h),c,1f,rim);
            if (Fill>0f)
                Fade(0,h-5,w,4,Alpha(Accent,0f),Alpha(Accent,.52f*Fill),true);
        }
    }
}
