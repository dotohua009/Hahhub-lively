using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// Batch many premultiplied sprites into one partial overlay. All coordinates passed by effects are calibrated pixels.
internal sealed class ParticleSprite : IDisposable {
    public readonly int w,h;public readonly uint[] data;
    GCHandle pin;Bitmap bmp;
    public ParticleSprite(int width,int height){w=width;h=height;data=new uint[w*h];}
    public ParticleSprite(Bitmap bmp,Rectangle src){
        w=src.Width;h=src.Height;data=new uint[w*h];
        var image=bmp.LockBits(src,ImageLockMode.ReadOnly,PixelFormat.Format32bppPArgb);
        try{unsafe{fixed(uint* dest=data){for(int y=0;y<h;y++)Buffer.MemoryCopy((byte*)image.Scan0+y*image.Stride,dest+y*w,w*4,w*4);}}}
        finally{bmp.UnlockBits(image);}
    }
    public Bitmap AsBitmap(){
        if(bmp==null){
            pin=GCHandle.Alloc(data,GCHandleType.Pinned);
            bmp=new Bitmap(w,h,w*4,PixelFormat.Format32bppPArgb,pin.AddrOfPinnedObject());
        }
        return bmp;
    }
    public void Dispose(){
        if(bmp!=null){bmp.Dispose();bmp=null;}
        if(pin.IsAllocated)pin.Free();
    }
}
internal sealed class ParticleSurface : IDisposable {
    readonly float scale;readonly int w,h;readonly uint[] data;
    GCHandle pin;Bitmap image;Rectangle area;
    public readonly Rectangle World;
    public ParticleSurface(float scale,Rectangle world){
        World=world;
        this.scale=scale;w=(int)Math.Ceiling(world.Width*scale);h=(int)Math.Ceiling(world.Height*scale);data=new uint[w*h];
        pin=GCHandle.Alloc(data,GCHandleType.Pinned);image=new Bitmap(w,h,w*4,PixelFormat.Format32bppPArgb,pin.AddrOfPinnedObject());
    }
    public void Begin(){
        if(area.IsEmpty)return;
        var r=area;r.Inflate(1,1);r.Intersect(new Rectangle(0,0,w,h));
        if(r.Left==0&&r.Width==w)Array.Clear(data,r.Top*w,r.Height*w);
        else for(int y=r.Top;y<r.Bottom;y++)Array.Clear(data,y*w+r.Left,r.Width);
        area=Rectangle.Empty;
    }
    void Touch(int x,int y,int r,int b){
        var box=Rectangle.FromLTRB(x,y,r,b);area=area.IsEmpty?box:Rectangle.Union(area,box);
    }
    static uint Dim(uint c,uint k){return ((((c&0xff00ff)*k>>8)&0xff00ff)|((((c>>8)&0xff00ff)*k)&0xff00ff00));}
    static uint Over(uint src,uint dst){uint alpha=src>>24;return alpha==255||dst==0?src:src+Dim(dst,256-alpha);}
    // Additive premultiplied glow with hot-core overflow into green/blue so overlapping embers turn incandescent.
    static uint AddGlow(uint src,uint dst){
        if(dst==0)return src;
        int sr=(int)((src>>16)&255),sg=(int)((src>>8)&255),sb=(int)(src&255),sa=(int)(src>>24);
        int dr=(int)((dst>>16)&255),dg=(int)((dst>>8)&255),db=(int)(dst&255),da=(int)(dst>>24);
        int r=sr+dr,g=sg+dg,b=sb+db;
        if(r>255){int ex=r-255;r=255;g+=ex>>1;b+=ex>>2;}
        if(g>255){int ex=g-255;g=255;b+=ex>>1;}
        if(b>255)b=255;
        int a=da+sa-((da*sa)>>8);
        int m=r>g?(r>b?r:b):(g>b?g:b);
        if(a<m)a=m;if(a>255)a=255;
        return (uint)((a<<24)|(r<<16)|(g<<8)|b);
    }
    public unsafe void Stamp(ParticleSprite sprite,float cx,float cy,float width,float height,float angle=0,int opacity=255){
        StampCore(sprite,cx,cy,width,height,angle,opacity,false);
    }
    public unsafe void StampAdd(ParticleSprite sprite,float cx,float cy,float width,float height,float angle=0,int opacity=255){
        StampCore(sprite,cx,cy,width,height,angle,opacity,true);
    }
    unsafe void StampCore(ParticleSprite sprite,float cx,float cy,float width,float height,float angle,int opacity,bool additive){
        width*=scale;height*=scale;cx=(cx-World.X)*scale;cy=(cy-World.Y)*scale;if(width<.6f||height<.6f||opacity<=0)return;
        if(angle==0f){
            float hx=width*.5f,hy=height*.5f;
            int left=Math.Max(0,(int)Math.Floor(cx-hx)),right=Math.Min(w,(int)Math.Ceiling(cx+hx)),top=Math.Max(0,(int)Math.Floor(cy-hy)),bottom=Math.Min(h,(int)Math.Ceiling(cy+hy));
            if(left>=right||top>=bottom)return;Touch(left,top,right,bottom);
            int sw=sprite.w,sh=sprite.h;
            int du=(int)(sw/width*65536f),dv=(int)(sh/height*65536f);
            int uStart=(int)(sw*.5f*65536f+(left+.5f-cx)*du);
            int v=(int)(sh*.5f*65536f+(top+.5f-cy)*dv);
            uint op=(uint)(opacity+1);
            fixed(uint* source=sprite.data, dest=data){
                if(!additive&&opacity>=255){
                    for(int y=top;y<bottom;y++,v+=dv){
                        int iy=v>>16;if((uint)iy>=(uint)sh)continue;
                        uint* sRow=source+iy*sw, dRow=dest+y*w;
                        int u=uStart;
                        for(int x=left;x<right;x++,u+=du){
                            int ix=u>>16;if((uint)ix>=(uint)sw)continue;
                            uint pix=sRow[ix],a=pix>>24;if(a==0)continue;
                            dRow[x]=a==255||dRow[x]==0?pix:pix+Dim(dRow[x],256-a);
                        }
                    }
                }else if(additive){
                    for(int y=top;y<bottom;y++,v+=dv){
                        int iy=v>>16;if((uint)iy>=(uint)sh)continue;
                        uint* sRow=source+iy*sw, dRow=dest+y*w;
                        int u=uStart;
                        for(int x=left;x<right;x++,u+=du){
                            int ix=u>>16;if((uint)ix>=(uint)sw)continue;
                            uint pix=sRow[ix];if((pix>>24)==0)continue;
                            if(opacity<255)pix=Dim(pix,op);
                            dRow[x]=AddGlow(pix,dRow[x]);
                        }
                    }
                }else{
                    for(int y=top;y<bottom;y++,v+=dv){
                        int iy=v>>16;if((uint)iy>=(uint)sh)continue;
                        uint* sRow=source+iy*sw, dRow=dest+y*w;
                        int u=uStart;
                        for(int x=left;x<right;x++,u+=du){
                            int ix=u>>16;if((uint)ix>=(uint)sw)continue;
                            uint pix=sRow[ix];if((pix>>24)==0)continue;
                            pix=Dim(pix,op);
                            dRow[x]=Over(pix,dRow[x]);
                        }
                    }
                }
            }
            return;
        }
        float c=(float)Math.Cos(angle),s=(float)Math.Sin(angle),hxR=(Math.Abs(width*c)+Math.Abs(height*s))*.5f,hyR=(Math.Abs(width*s)+Math.Abs(height*c))*.5f;
        int leftR=Math.Max(0,(int)Math.Floor(cx-hxR)),rightR=Math.Min(w,(int)Math.Ceiling(cx+hxR)),topR=Math.Max(0,(int)Math.Floor(cy-hyR)),bottomR=Math.Min(h,(int)Math.Ceiling(cy+hyR));
        if(leftR>=rightR||topR>=bottomR)return;Touch(leftR,topR,rightR,bottomR);
        float sx=sprite.w/width*65536,sy=sprite.h/height*65536;
        int duR=(int)(c*sx),dvR=(int)(-s*sy),uy=(int)(s*sx),vy=(int)(c*sy);
        int u0=(int)((sprite.w*.5f)*65536+(leftR+.5f-cx)*duR+(topR+.5f-cy)*uy);
        int v0=(int)((sprite.h*.5f)*65536+(leftR+.5f-cx)*dvR+(topR+.5f-cy)*vy);
        fixed(uint* source=sprite.data, dest=data){
            int sw=sprite.w,sh=sprite.h;
            for(int y=topR;y<bottomR;y++,u0+=uy,v0+=vy){
                uint* row=dest+y*w;int u=u0,v=v0;
                for(int x=leftR;x<rightR;x++,u+=duR,v+=dvR){
                    int ix=u>>16,iy=v>>16;if((uint)ix>=(uint)sw||(uint)iy>=(uint)sh)continue;
                    uint pix=source[iy*sw+ix];if((pix>>24)==0)continue;
                    if(opacity<255)pix=Dim(pix,(uint)(opacity+1));
                    row[x]=additive?AddGlow(pix,row[x]):Over(pix,row[x]);
                }
            }
        }
    }
    // A subpixel ember is distributed across four pixels so thin trails remain continuous.
    void Spot(float x,float y,uint color,bool additive){
        int ix=(int)Math.Floor(x),iy=(int)Math.Floor(y);
        if(ix<0||ix+1>=w||iy<0||iy+1>=h)return;
        int ax=(int)((x-ix)*255),ay=(int)((y-iy)*255),i=iy*w+ix;
        Accumulate(i,color,(256-ax)*(256-ay),additive);Accumulate(i+1,color,ax*(256-ay),additive);
        Accumulate(i+w,color,(256-ax)*ay,additive);Accumulate(i+w+1,color,ax*ay,additive);
    }
    void Accumulate(int i,uint c,int weight,bool additive){
        if(weight>255){uint v=Dim(c,(uint)(weight>>8));data[i]=additive?AddGlow(v,data[i]):Over(v,data[i]);}
    }
    public void Stroke(PointF a,PointF b,int rgb,float opacity,float width){
        StrokeCore(a,b,rgb,opacity,width,false);
    }
    public void StrokeAdd(PointF a,PointF b,int rgb,float opacity,float width){
        StrokeCore(a,b,rgb,opacity,width,true);
    }
    void StrokeCore(PointF a,PointF b,int rgb,float opacity,float width,bool additive){
        if(opacity<=0)return;
        float x=(a.X-World.X)*scale,y=(a.Y-World.Y)*scale,dx=(b.X-a.X)*scale,dy=(b.Y-a.Y)*scale;
        int n=Math.Max(1,(int)Math.Ceiling(Math.Max(Math.Abs(dx),Math.Abs(dy))));
        uint color=Dim((uint)rgb|0xff000000,(uint)(Math.Min(1,opacity*Math.Max(.7f,width*scale))*255+1));
        int left=Math.Max(0,(int)Math.Floor(Math.Min(x,x+dx))-1),top=Math.Max(0,(int)Math.Floor(Math.Min(y,y+dy))-1);
        int right=Math.Min(w,(int)Math.Ceiling(Math.Max(x,x+dx))+2),bottom=Math.Min(h,(int)Math.Ceiling(Math.Max(y,y+dy))+2);
        if(left>=right||top>=bottom)return;Touch(left,top,right,bottom);
        dx/=n;dy/=n;for(int i=0;i<=n;i++,x+=dx,y+=dy)Spot(x,y,color,additive);
    }
    public unsafe void BlitTo(uint* dstPixels,int dstW,int dstH){
        if(dstPixels==null||dstW<=0||dstH<=0)return;
        if(area.IsEmpty){
            int total=dstW*dstH;ulong* p64=(ulong*)dstPixels;int pairs=total>>1;
            for(int i=0;i<pairs;i++)p64[i]=0;
            if((total&1)!=0)dstPixels[total-1]=0;
            return;
        }
        int stepX=(int)(((long)w<<16)/dstW), stepY=(int)(((long)h<<16)/dstH);
        int syFp=stepY>>1;
        fixed(uint* src=data){
            for(int y=0;y<dstH;y++,syFp+=stepY){
                int sy=syFp>>16;if(sy>=h)sy=h-1;
                uint* dRow=dstPixels+y*dstW;
                if(sy<area.Top||sy>=area.Bottom){
                    ulong* d64=(ulong*)dRow;int pairs=dstW>>1;
                    for(int i=0;i<pairs;i++)d64[i]=0;
                    if((dstW&1)!=0)dRow[dstW-1]=0;
                    continue;
                }
                uint* sRow=src+sy*w;
                int sxFp=stepX>>1;
                for(int x=0;x<dstW;x++,sxFp+=stepX){
                    int sx=sxFp>>16;if(sx>=w)sx=w-1;
                    dRow[x]=sRow[sx];
                }
            }
        }
    }
    public unsafe void BlitOverTo(uint* dstPixels,int dstW,int dstH){
        if(dstPixels==null||dstW<=0||dstH<=0||area.IsEmpty)return;
        int y0=Math.Max(0,area.Top), y1=Math.Min(h,area.Bottom);
        int x0=Math.Max(0,area.Left), x1=Math.Min(w,area.Right);
        if(x0>=x1||y0>=y1)return;
        double scaleX=(double)dstW/w, scaleY=(double)dstH/h;
        fixed(uint* src=data){
            for(int sy=y0;sy<y1;sy++){
                uint* sRow=src+sy*w;
                int dy0=(int)(sy*scaleY), dy1=(int)((sy+1)*scaleY);
                if(dy1<=dy0)dy1=dy0+1;if(dy1>dstH)dy1=dstH;
                for(int sx=x0;sx<x1;sx++){
                    uint pix=sRow[sx];
                    if(pix==0)continue;
                    int dx0=(int)(sx*scaleX), dx1=(int)((sx+1)*scaleX);
                    if(dx1<=dx0)dx1=dx0+1;if(dx1>dstW)dx1=dstW;
                    uint a=pix>>24;
                    if(a==255){
                        for(int dy=dy0;dy<dy1;dy++){
                            uint* dRow=dstPixels+dy*dstW;
                            for(int dx=dx0;dx<dx1;dx++)dRow[dx]=pix;
                        }
                    }else{
                        uint inv=256-a;
                        for(int dy=dy0;dy<dy1;dy++){
                            uint* dRow=dstPixels+dy*dstW;
                            for(int dx=dx0;dx<dx1;dx++){
                                uint d=dRow[dx];
                                dRow[dx]=d==0?pix:pix+Dim(d,inv);
                            }
                        }
                    }
                }
            }
        }
    }
    public void Present(Graphics g){
        if(area.IsEmpty)return;
        var r=area;r.Inflate(1,1);r.Intersect(new Rectangle(0,0,w,h));
        var save=g.Save();
        g.SmoothingMode=SmoothingMode.None;g.PixelOffsetMode=PixelOffsetMode.Half;g.InterpolationMode=InterpolationMode.NearestNeighbor;
        g.DrawImage(image,new RectangleF(World.X+r.X/scale,World.Y+r.Y/scale,r.Width/scale,r.Height/scale),r,GraphicsUnit.Pixel);
        g.Restore(save);
    }
    public void Dispose(){if(image!=null){image.Dispose();image=null;}if(pin.IsAllocated)pin.Free();}
}
