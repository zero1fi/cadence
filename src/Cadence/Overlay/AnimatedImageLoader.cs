using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cadence.Core;

namespace Cadence.Overlay;

/// <summary>Decoded, display-sized frames of an image. Single-frame images have one frame and no delays.</summary>
public sealed class AnimatedImageData
{
    public AnimatedImageData(BitmapSource[] frames, int[] delaysMs)
    {
        Frames = frames;
        DelaysMs = delaysMs;
    }

    public BitmapSource[] Frames { get; }
    public int[] DelaysMs { get; }
    public bool IsAnimated => Frames.Length > 1;
}

/// <summary>
/// Decodes GIFs (with proper frame offsets, delays and disposal) and still images on a
/// background STA thread, pre-scaled to the exact pixel size the HUD shows them at, so
/// playback is just swapping frozen bitmaps. Results are shared between views.
/// </summary>
public static class AnimatedImageLoader
{
    private const int MaxFrames = 600;
    private static readonly Dictionary<string, WeakReference<AnimatedImageData>> Cache = new();

    public static Task<AnimatedImageData?> LoadAsync(string path, int maxPixelSize)
    {
        string key = $"{path}|{maxPixelSize}";
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var weak) && weak.TryGetTarget(out var cached))
                return Task.FromResult<AnimatedImageData?>(cached);
        }

        var tcs = new TaskCompletionSource<AnimatedImageData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var data = Decode(path, maxPixelSize);
                if (data != null)
                    lock (Cache) Cache[key] = new WeakReference<AnimatedImageData>(data);
                tcs.SetResult(data);
            }
            catch (Exception ex)
            {
                ErrorLog.Write($"Image decode failed ({path})", ex);
                tcs.SetResult(null);
            }
        })
        {
            IsBackground = true,
            Name = "Cadence image decoder",
            Priority = ThreadPriority.BelowNormal,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static AnimatedImageData? Decode(string path, int maxPixelSize)
    {
        if (!File.Exists(path)) return null;
        byte[] bytes = File.ReadAllBytes(path); // never keep the file locked
        using var stream = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

        if (decoder is GifBitmapDecoder gif && gif.Frames.Count > 1)
            return DecodeGif(gif, maxPixelSize);

        var single = Scale(decoder.Frames[0], maxPixelSize);
        return new AnimatedImageData(new[] { single }, Array.Empty<int>());
    }

    private static AnimatedImageData DecodeGif(GifBitmapDecoder gif, int maxPixelSize)
    {
        int canvasW = ReadUShort(gif.Metadata as BitmapMetadata, "/logscrdesc/Width", gif.Frames[0].PixelWidth);
        int canvasH = ReadUShort(gif.Metadata as BitmapMetadata, "/logscrdesc/Height", gif.Frames[0].PixelHeight);
        if (canvasW <= 0 || canvasH <= 0) { canvasW = gif.Frames[0].PixelWidth; canvasH = gif.Frames[0].PixelHeight; }

        double scale = Math.Min(1.0, maxPixelSize / (double)Math.Max(canvasW, canvasH));
        int outW = Math.Max(1, (int)Math.Round(canvasW * scale));
        int outH = Math.Max(1, (int)Math.Round(canvasH * scale));

        int count = Math.Min(gif.Frames.Count, MaxFrames);
        var frames = new BitmapSource[count];
        var delays = new int[count];

        BitmapSource? canvas = null;       // composed full-size frame so far
        BitmapSource? beforeFrame = null;  // for disposal "restore previous"
        var fullRect = new Rect(0, 0, canvasW, canvasH);

        for (int i = 0; i < count; i++)
        {
            BitmapFrame frame = gif.Frames[i];
            var meta = frame.Metadata as BitmapMetadata;
            int left = ReadUShort(meta, "/imgdesc/Left", 0);
            int top = ReadUShort(meta, "/imgdesc/Top", 0);
            int width = ReadUShort(meta, "/imgdesc/Width", frame.PixelWidth);
            int height = ReadUShort(meta, "/imgdesc/Height", frame.PixelHeight);
            int delay = ReadUShort(meta, "/grctlext/Delay", 10) * 10;
            int disposal = ReadByte(meta, "/grctlext/Disposal", 0);
            delays[i] = delay <= 10 ? 100 : delay; // browsers treat 0–10 ms as 100 ms

            beforeFrame = canvas;
            var frameRect = new Rect(left, top, width, height);
            canvas = Render(canvasW, canvasH, dc =>
            {
                if (beforeFrame != null) dc.DrawImage(beforeFrame, fullRect);
                dc.DrawImage(frame, frameRect);
            });

            frames[i] = scale < 1.0 ? Render(outW, outH, dc => dc.DrawImage(canvas, new Rect(0, 0, outW, outH)), highQuality: true) : canvas;

            // Prepare the base for the next frame according to this frame's disposal method.
            if (disposal == 2)
            {
                var composed = canvas;
                var clear = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(fullRect), new RectangleGeometry(frameRect));
                canvas = Render(canvasW, canvasH, dc =>
                {
                    dc.PushClip(clear);
                    dc.DrawImage(composed, fullRect);
                    dc.Pop();
                });
            }
            else if (disposal == 3)
            {
                canvas = beforeFrame;
            }
        }

        return new AnimatedImageData(frames, delays);
    }

    private static BitmapSource Scale(BitmapSource source, int maxPixelSize)
    {
        double scale = Math.Min(1.0, maxPixelSize / (double)Math.Max(source.PixelWidth, source.PixelHeight));
        int w = Math.Max(1, (int)Math.Round(source.PixelWidth * scale));
        int h = Math.Max(1, (int)Math.Round(source.PixelHeight * scale));
        var result = Render(w, h, dc => dc.DrawImage(source, new Rect(0, 0, w, h)), highQuality: true);
        return result;
    }

    private static BitmapSource Render(int w, int h, Action<DrawingContext> draw, bool highQuality = false)
    {
        var visual = new DrawingVisual();
        if (highQuality) RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen()) draw(dc);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    private static int ReadUShort(BitmapMetadata? meta, string query, int fallback)
    {
        try
        {
            if (meta?.GetQuery(query) is ushort v) return v;
        }
        catch (Exception)
        {
            // Malformed metadata: use the fallback.
        }
        return fallback;
    }

    private static int ReadByte(BitmapMetadata? meta, string query, int fallback)
    {
        try
        {
            if (meta?.GetQuery(query) is byte v) return v;
        }
        catch (Exception)
        {
            // Malformed metadata: use the fallback.
        }
        return fallback;
    }
}
