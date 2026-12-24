using System;
using System.Collections;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;
using Object=UnityEngine.Object;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private void ShareOverview()
        {
            if (copying || !statsOpen || !overview || !overview.gameObject.activeInHierarchy) return;
            ClearHistoryTip();
            copying=true;
            shareButton.interactable=false;
            shareLabel.text="COPYING…";
            try { MelonCoroutines.Start(CopyOverview(overview)); }
            catch (Exception ex) { FinishCopy(ex); }
        }

        private IEnumerator CopyOverview(RectTransform card)
        {
            yield return new WaitForEndOfFrame();
            Texture2D capture=null;
            var previous=RenderTexture.active;
            try
            {
                if (!card || card!=overview || !card.gameObject.activeInHierarchy || mod.history!=this)
                {
                    copying=false;
                    if (shareLabel) shareLabel.text="SHARE";
                    if (shareButton) shareButton.interactable=true;
                    yield break;
                }
                // Capture only the opaque overview. Do not include the game, tabs,
                // clipboard confirmation or whatever is behind the History window.
                var lo=RectTransformUtility.WorldToScreenPoint(null,card.TransformPoint(
                    new Vector3(card.rect.xMin,card.rect.yMin,0)));
                var hi=RectTransformUtility.WorldToScreenPoint(null,card.TransformPoint(
                    new Vector3(card.rect.xMax,card.rect.yMax,0)));
                int x=Mathf.CeilToInt(lo.x),y=Mathf.CeilToInt(lo.y);
                int w=Mathf.FloorToInt(hi.x)-x,h=Mathf.FloorToInt(hi.y)-y;
                if (x<0 || y<0 || w<1 || h<1 || x+w>Screen.width || y+h>Screen.height)
                    throw new InvalidOperationException("Overview is outside the viewport.");
                RenderTexture.active=null;
                capture=new Texture2D(w,h,TextureFormat.RGBA32,false);
                capture.ReadPixels(new Rect(x,y,w,h),0,0,false);
                ClipboardDib.Copy(capture);
                FinishCopy(null);
            }
            catch (Exception ex) { FinishCopy(ex); }
            finally
            {
                RenderTexture.active=previous;
                if (capture) Object.Destroy(capture);
            }
        }

        private void FinishCopy(Exception error)
        {
            copying=false;
            if (error!=null) mod.LoggerInstance.Warning($"Sharing stats: {error}");
            if (!shareButton || !shareLabel) return;
            shareButton.interactable=statsOpen && overview && overview.gameObject.activeInHierarchy;
            shareLabel.text=error==null?"COPIED!":"RETRY SHARE";
            shareUntil=Time.unscaledTime+2.5f;
        }
    }

    // The Windows clipboard owns the movable block once SetClipboardData succeeds.
    private static class ClipboardDib
    {
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] private static extern bool EmptyClipboard();
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format,IntPtr data);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr handle);

        internal static void Copy(Texture2D image)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            int width=image.width,height=image.height;
            var pixels=image.GetPixels32(0);
            var dib=StatsBitmap.ForSharing(width,height,MemoryMarshal.AsBytes(pixels.AsSpan()));
            GC.KeepAlive(pixels);
            var block=GlobalAlloc(2,new UIntPtr(checked((uint)dib.Length*4)));
            if (block==IntPtr.Zero) throw new OutOfMemoryException();
            try
            {
                var address=GlobalLock(block);
                if (address==IntPtr.Zero) throw new InvalidOperationException("Could not lock clipboard memory.");
                try { Marshal.Copy(dib,0,address,dib.Length); }
                finally { GlobalUnlock(block); }
                var owner=GetActiveWindow();
                if (owner==IntPtr.Zero || !OpenClipboard(owner)) throw new InvalidOperationException("Clipboard busy.");
                try
                {
                    if (!EmptyClipboard() || SetClipboardData(8,block)==IntPtr.Zero)
                        throw new InvalidOperationException("Could not copy stats.");
                    block=IntPtr.Zero;
                }
                finally { CloseClipboard(); }
            }
            finally { if (block!=IntPtr.Zero) GlobalFree(block); }
        }
    }
}
