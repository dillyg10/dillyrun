using System;
using System.IO;
using System.IO.Compression;

namespace Dillyrun;

internal static class StatsBitmap
{
    private const int HeaderWords=10, CreditWidth=360, CreditHeight=32, Scale=4;

    // Apply the credit to the clipboard buffer only. The overview on screen
    // never needs a temporary overlay, even for the frame being captured.
    internal static int[] ForSharing(int width,int height,ReadOnlySpan<byte> rgba)
    {
        var dib=FromRgba(width,height,rgba);
        int w=(int)Math.Round(width*CreditWidth/1720d);
        int h=(int)Math.Round(height*CreditHeight/862d);
        if (w==0 || h==0) return dib;

        const int sw=CreditWidth*Scale, sh=CreditHeight*Scale;
        using var source=typeof(StatsBitmap).Assembly.GetManifestResourceStream("Dillyrun.ShareCredit.bgra.gz");
        using var gzip=new GZipStream(source,CompressionMode.Decompress);
        using var raw=new MemoryStream(sw*sh*4);
        gzip.CopyTo(raw);
        if (raw.Length!=sw*sh*4) throw new InvalidDataException("Unexpected share credit dimensions.");
        var pixels=raw.GetBuffer();

        // Downsample the premultiplied artwork before blending. Its rows
        // start at the top, whereas the clipboard DIB begins at the bottom.
        for (int y=0;y<h;y++)
        {
            int top=y*sh/h, bottom=Math.Max(top+1,(y+1)*sh/h);
            int dest=HeaderWords+(h-1-y)*width+width-w;
            for (int x=0;x<w;x++)
            {
                int left=x*sw/w, right=Math.Max(left+1,(x+1)*sw/w);
                int b=0,g=0,r=0,a=0;
                for (int sy=top;sy<bottom;sy++)
                for (int sx=left;sx<right;sx++)
                {
                    int i=(sy*sw+sx)*4;
                    b+=pixels[i]; g+=pixels[i+1]; r+=pixels[i+2]; a+=pixels[i+3];
                }
                int n=(right-left)*(bottom-top), original=dib[dest+x];
                int Blend(int color,int channel) =>
                    (color+(int)((long)(255*n-a)*(channel&255)/255)+n/2)/n;
                dib[dest+x]=unchecked((int)0xff000000) | (Blend(r,original>>16)<<16) |
                    (Blend(g,original>>8)<<8) | Blend(b,original);
            }
        }
        return dib;
    }

    // Windows CF_DIB needs a BITMAPINFOHEADER followed by opaque BGRA.
    // A positive height keeps Unity's bottom-to-top scanline ordering.
    internal static int[] FromRgba(int width,int height,ReadOnlySpan<byte> rgba)
    {
        if (width<=0 || height<=0 || rgba.Length!=checked(width*height*4))
            throw new ArgumentException("Unexpected screenshot dimensions.");
        var dib=new int[HeaderWords+rgba.Length/4];
        dib[0]=40;
        dib[1]=width;
        dib[2]=height;
        dib[3]=(32<<16)|1;
        dib[5]=rgba.Length;
        for (int i=0;i<rgba.Length;i+=4)
            dib[HeaderWords+i/4]=unchecked((int)0xff000000)|(rgba[i]<<16)|(rgba[i+1]<<8)|rgba[i+2];
        return dib;
    }
}
