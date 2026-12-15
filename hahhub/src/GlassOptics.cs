using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

// Render each shard's transmission, reflection and sheen in the same pass over its covered pixels.
internal sealed unsafe class GlassOptics : IDisposable {
    Surface.Dib layer;
    [DllImport("msvcrt.dll",CallingConvention=CallingConvention.Cdecl)]
    static extern IntPtr memset(IntPtr dest,int value,UIntPtr bytes);

    static uint Mix(uint a,uint b,int weight){
        uint t=(uint)weight,s=256-t;
        return ((((a&0xff00ff)*s+(b&0xff00ff)*t)>>8)&0xff00ff)|((((a&0xff00)*s+(b&0xff00)*t)>>8)&0xff00);
    }
    static uint TexelPtr(byte* scan0,int stride,int maxX,int maxY,int x,int y){
        if(x<0)x=0;else if(x>maxX)x=maxX;
        if(y<0)y=0;else if(y>maxY)y=maxY;
        return ((uint*)(scan0+y*stride))[x]&0xffffff;
    }
    public static Color SamplePoint(Bitmap image,Rectangle sample,float x,float y){
        int px=Math.Max(0,Math.Min(Math.Min(sample.Width,image.Width)-1,(int)x-sample.X));
        int py=Math.Max(0,Math.Min(Math.Min(sample.Height,image.Height)-1,(int)y-sample.Y));
        var fmt=image.PixelFormat==PixelFormat.Format32bppRgb?PixelFormat.Format32bppRgb:PixelFormat.Format32bppArgb;
        var data=image.LockBits(new Rectangle(px,py,1,1),ImageLockMode.ReadOnly,fmt);
        try{
            uint c=*(uint*)data.Scan0;
            return Color.FromArgb((int)((c>>16)&255),(int)((c>>8)&255),(int)(c&255));
        }finally{image.UnlockBits(data);}
    }
    public void Draw(Graphics g,Bitmap image,Rectangle sample,PointF center,float xs,float ys,float radius,
                     float front,Pattern shape,float unit,int dx,int dy,int step=1){
        DrawCore(g,null,0,0,image,sample,center,xs,ys,radius,front,shape,unit,dx,dy,step);
    }
    public void DrawDirect(Surface.Dib dest,int w,int h,Bitmap image,Rectangle sample,PointF center,float xs,float ys,float radius,
                     float front,Pattern shape,float unit,int step=1){
        DrawCore(null,dest,w,h,image,sample,center,xs,ys,radius,front,shape,unit,0,0,step);
    }
    void DrawCore(Graphics g,Surface.Dib dest,int destW,int destH,Bitmap image,Rectangle sample,PointF center,float xs,float ys,float radius,
                     float front,Pattern shape,float unit,int dx,int dy,int step){
        // Anchor the optical transform to the key even when the capture rectangle moves.
        center=new PointF(center.X+dx,center.Y+dy);
        var area=Rectangle.Intersect(Rectangle.FromLTRB((int)Math.Floor(center.X-radius),(int)Math.Floor(center.Y-radius),
            (int)Math.Ceiling(center.X+radius),(int)Math.Ceiling(center.Y+radius)),sample);
        if(area.Width<=0||area.Height<=0)return;
        // Snap the reduced reflection buffer to screen pixels so pressure never shifts the cracks.
        var grid=Rectangle.FromLTRB(area.Left/step,area.Top/step,(area.Right+step-1)/step,(area.Bottom+step-1)/step);
        center=new PointF(center.X/step,center.Y/step);xs/=step;ys/=step;radius/=step;unit/=step;
        area=grid;
        if(layer==null||layer.bitmap.Width<area.Width||layer.bitmap.Height<area.Height){
            var size=new Size(Math.Max(layer==null?0:layer.bitmap.Width,(area.Width+63)/64*64),
                              Math.Max(layer==null?0:layer.bitmap.Height,(area.Height+63)/64*64));
            Dispose();layer=new Surface.Dib(size,PixelFormat.Format32bppPArgb);
        }
        int layerW=layer.bitmap.Width;
        memset(layer.pixels,0,(UIntPtr)((long)area.Height*layerW*4));
        var source=image.LockBits(new Rectangle(Point.Empty,sample.Size),ImageLockMode.ReadOnly,
            image.PixelFormat==PixelFormat.Format32bppRgb?PixelFormat.Format32bppRgb:PixelFormat.Format32bppArgb);
        try{
            byte* srcScan=(byte*)source.Scan0;
            int srcStride=source.Stride,srcMaxX=source.Width-1,srcMaxY=source.Height-1;
            uint* dstPixels=(uint*)layer.pixels;
            foreach(var facet in shape.facets){
                if(front<=facet.enter)continue;
                var polygon=facet.Visible(front,center,xs,ys);
                if(polygon.Length>=3)Fill(srcScan,srcStride,srcMaxX,srcMaxY,dstPixels,layerW,sample.Location,area,polygon,facet,center,radius,xs,ys,unit,step);
            }
        }finally{image.UnlockBits(source);}
        if(dest!=null){
            BlitOver(dest,destW,destH,area,layerW,step);
            return;
        }
        var target=new Rectangle(area.X*step-dx,area.Y*step-dy,area.Width*step,area.Height*step);
        var previous=g.InterpolationMode;var offset=g.PixelOffsetMode;
        if(step>1){
            g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
        }
        g.DrawImage(layer.bitmap,target,0,0,area.Width,area.Height,GraphicsUnit.Pixel);
        if(step>1){g.PixelOffsetMode=offset;g.InterpolationMode=previous;}
    }
    void BlitOver(Surface.Dib dest,int destW,int destH,Rectangle area,int layerW,int step){
        uint* srcBase=(uint*)layer.pixels;
        uint* dstBase=(uint*)dest.pixels;
        int aw=area.Width,ah=area.Height,ox=area.X*step,oy=area.Y*step;
        if(step==1){
            int x0=Math.Max(0,-ox),y0=Math.Max(0,-oy);
            int x1=Math.Min(aw,destW-ox),y1=Math.Min(ah,destH-oy);
            if(x0>=x1||y0>=y1)return;
            for(int y=y0;y<y1;y++){
                uint* sRow=srcBase+y*layerW;
                uint* dRow=dstBase+(oy+y)*destW+ox;
                for(int x=x0;x<x1;x++){
                    uint pix=sRow[x];if(pix==0)continue;
                    uint a=pix>>24;
                    if(a==255||dRow[x]==0)dRow[x]=pix;
                    else{
                        uint under=dRow[x],inv=256-a;
                        uint rb=(((under&0xff00ff)*inv)>>8)&0xff00ff;
                        uint ag=((((under>>8)&0xff00ff)*inv)&0xff00ff00);
                        dRow[x]=pix+rb+ag;
                    }
                }
            }
            return;
        }
        int dx0=Math.Max(0,ox),dy0=Math.Max(0,oy);
        int dx1=Math.Min(destW,ox+aw*step),dy1=Math.Min(destH,oy+ah*step);
        if(dx0>=dx1||dy0>=dy1)return;
        for(int y=dy0;y<dy1;y++){
            uint* sRow=srcBase+((y-oy)/step)*layerW;
            uint* dRow=dstBase+y*destW;
            for(int x=dx0;x<dx1;x++){
                uint pix=sRow[(x-ox)/step];if(pix==0)continue;
                uint a=pix>>24;
                if(a==255||dRow[x]==0)dRow[x]=pix;
                else{
                    uint under=dRow[x],inv=256-a;
                    uint rb=(((under&0xff00ff)*inv)>>8)&0xff00ff;
                    uint ag=((((under>>8)&0xff00ff)*inv)&0xff00ff00);
                    dRow[x]=pix+rb+ag;
                }
            }
        }
    }
    void Fill(byte* srcScan,int srcStride,int srcMaxX,int srcMaxY,uint* dstPixels,int layerW,Point crop,Rectangle area,PointF[] polygon,Facet facet,PointF center,float radius,float xs,float ys,float unit,int step){
        float nx=facet.nx,ny=facet.ny,xx=1-2*nx*nx,xy=-2*nx*ny,yy=1-2*ny*ny;
        float absTone=Math.Abs(facet.tone);
        float shift=(7+10*absTone)*unit,offset=(31+20*absTone)*unit;
        uint ambient=TexelPtr(srcScan,srcStride,srcMaxX,srcMaxY,(int)((center.X+nx*offset)*step)-crop.X,(int)((center.Y+ny*offset)*step)-crop.Y);
        uint highlight=Mix(0xffffff,ambient,162);
        float top=polygon[0].Y,bottom=top,low=float.MaxValue,hi=float.MinValue;
        for(int i=0;i<polygon.Length;i++){float py=polygon[i].Y;if(py<top)top=py;if(py>bottom)bottom=py;}
        foreach(var p in facet.points){
            float projection=p[0]*xs*nx+p[1]*ys*ny;if(projection<low)low=projection;if(projection>hi)hi=projection;}
        float inv=1/Math.Max(1,hi-low);
        float hlScale=78+28*absTone;
        int yStart=Math.Max(area.Top,(int)Math.Ceiling(top-.5f)),yEnd=Math.Min(area.Bottom,(int)Math.Ceiling(bottom-.5f));
        if(yStart>=yEnd)return;
        float r2=radius*radius;
        int polyLen=polygon.Length;
        IntPtr srcBase=(IntPtr)srcScan,dstBase=(IntPtr)dstPixels;
        int rows=yEnd-yStart;
        int bands=rows>=64&&area.Width>=96?Math.Min(4,Environment.ProcessorCount):1;
        Action<int> runBand=band=>{
            int yb0=yStart+rows*band/bands,yb1=yStart+rows*(band+1)/bands;
            byte* sp=(byte*)srcBase; uint* dp=(uint*)dstBase;
            float* crossings=stackalloc float[polyLen];
            for(int y=yb0;y<yb1;y++){
                float py=y+.5f,ry=py-center.Y;
                float disc2=r2-ry*ry;if(disc2<=0)continue;
                float circle=(float)Math.Sqrt(disc2);
                int count=0;var prev=polygon[polyLen-1];
                for(int k=0;k<polyLen;k++){
                    var p=polygon[k];
                    if((prev.Y>py)!=(p.Y>py))crossings[count++]=prev.X+(py-prev.Y)*(p.X-prev.X)/(p.Y-prev.Y);
                    prev=p;
                }
                if(count>2){
                    for(int a=1;a<count;a++){float v=crossings[a];int b=a-1;while(b>=0&&crossings[b]>v){crossings[b+1]=crossings[b];b--;}crossings[b+1]=v;}
                }else if(count==2&&crossings[0]>crossings[1]){float temp=crossings[0];crossings[0]=crossings[1];crossings[1]=temp;}
                int sy=(int)((py-ny*shift)*step)-crop.Y;
                if(sy<0)sy=0;else if(sy>srcMaxY)sy=srcMaxY;
                uint* transRow=(uint*)(sp+sy*srcStride);
                float baseGradY=ry*ny-low;
                for(int j=0;j+1<count;j+=2){
                    float left=Math.Max(area.Left,Math.Max(center.X-circle,crossings[j]));
                    float right=Math.Min(area.Right,Math.Min(center.X+circle,crossings[j+1]));
                    if(left>=right)continue;
                    int first=(int)Math.Floor(left),end=(int)Math.Ceiling(right);
                    float rx=first+.5f-center.X;
                    double mx=center.X+(double)xx*rx+(double)xy*ry+nx*offset,my=center.Y+(double)xy*rx+(double)yy*ry+ny*offset;
                    var dest=dp+(y-area.Top)*layerW+first-area.Left;
                    float gradVal=(rx*nx+baseGradY)*inv,gradStep=nx*inv;
                    int disp=(int)(1.35f*absTone*unit*step);
                    if(disp<1&&absTone>.35f)disp=1;
                    for(int x=first;x<end;x++,mx+=xx,my+=xy,dest++,gradVal+=gradStep){
                        int tx=(int)((x+.5f-nx*shift)*step)-crop.X;
                        if(tx<0)tx=0;else if(tx>srcMaxX)tx=srcMaxX;
                        uint transmitted=transRow[tx]&0xffffff;
                        if(disp>0){
                            int txR=tx+disp;if(txR>srcMaxX)txR=srcMaxX;
                            int txB=tx-disp;if(txB<0)txB=0;
                            uint dispersed=(transRow[txR]&0xff0000u)|(transmitted&0x00ff00u)|(transRow[txB]&0x0000ffu);
                            transmitted=Mix(transmitted,dispersed,116);
                        }
                        int rx2=(int)(mx*step)-crop.X,ry2=(int)(my*step)-crop.Y;
                        if(rx2<0)rx2=0;else if(rx2>srcMaxX)rx2=srcMaxX;
                        if(ry2<0)ry2=0;else if(ry2>srcMaxY)ry2=srcMaxY;
                        uint reflected=((uint*)(sp+ry2*srcStride))[rx2]&0xffffff;
                        uint color=Mix(transmitted,reflected,122);
                        float grad=gradVal<0?0:gradVal>1?1:gradVal;
                        color=Mix(color,highlight,(int)((1-grad)*hlScale));
                        color=Mix(color,0x080e17,(int)(grad*24));
                        if(x>first&&x+1<end){
                            *dest=0xff000000|color;
                        }else{
                            int alpha=(int)(255*(Math.Min(right,x+1)-Math.Max(left,x)));
                            if(alpha>=255)*dest=0xff000000|color;
                            else if(alpha>0){
                                uint under=*dest;
                                *dest=((uint)(alpha+((under>>24)*(255-alpha)+127)/255)<<24)|Mix(under,color,alpha);
                            }
                        }
                    }
                }
            }
        };
        if(bands==1)runBand(0);else Parallel.For(0,bands,runBand);
    }
    public void Dispose(){if(layer!=null){layer.Dispose();layer=null;}}
}
