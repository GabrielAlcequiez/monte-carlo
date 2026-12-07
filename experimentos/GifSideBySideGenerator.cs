using SixLabors.Fonts;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Seq = MonteCarloSIR.Secuencial;
using Par = MonteCarloSIR.Paralelo;

namespace MonteCarloSIR.Experimentos;

/// <summary>
/// Genera la animación GIF side-by-side (Secuencial vs. Paralelo 8 núcleos) usando SixLabors.ImageSharp.
/// Reemplaza todo el codificador LZW/PNG/fuentes manuales por llamadas directas de librería.
/// </summary>
public static class GifSideBySideGenerator
{
    private const int CanvasW = 700;
    private const int CanvasH = 456;
    private const int MapSize = 300;
    private const int LeftMapX = 32;
    private const int RightMapX = 368;
    private const int MapY = 76;

    private static readonly Rgba32 BgDark     = new(15, 23, 42);
    private static readonly Rgba32 PanelBg    = new(30, 41, 59);
    private static readonly Rgba32 BorderCol  = new(51, 65, 85);
    private static readonly Rgba32 BlockLine  = new(100, 116, 139);
    private static readonly Rgba32 ColorS     = new(226, 232, 240);
    private static readonly Rgba32 ColorI     = new(239, 68, 68);
    private static readonly Rgba32 ColorR     = new(34, 197, 94);
    private static readonly Rgba32 ColorD     = new(17, 24, 39);
    private static readonly Rgba32 AccentCyan = new(56, 189, 248);
    private static readonly Rgba32 AccentAmb  = new(245, 158, 11);
    private static readonly Rgba32 AccentOk   = new(16, 185, 129);
    private static readonly Rgba32 BarBlue    = new(37, 99, 235);

    public static void Generate(
        string gifPath,
        string? previewPngPath,
        int rows = 1000,
        int cols = 1000,
        int days = 365,
        double pInf = 0.12,
        double pRec = 0.08,
        double pDie = 0.005,
        ulong seed = 20260412UL,
        int snapshotInterval = 3)
    {
        Console.WriteLine($"=== GENERANDO ANIMACIÓN SIDE-BY-SIDE ({gifPath}) ===");

        var seqFrames = new List<(int Day, byte[] Map, Seq.DailyStats Stats)>();
        var parFrames = new List<(int Day, byte[] Map, Par.DailyStats Stats, int Diff)>();
        var rawSeqByDay = new Dictionary<int, byte[]>();

        Console.WriteLine("  1/3 Capturando fotogramas secuenciales...");
        new Seq.SirdSequentialEngine(new Seq.SirdConfig(rows, cols, days, pInf, pRec, pDie, seed)).Run(
            onSnapshot: (day, grid, r, c, stats) =>
            {
                seqFrames.Add((day, DownsampleGrid(grid, r, c, MapSize), stats));
                rawSeqByDay[day] = grid;
            },
            snapshotInterval: snapshotInterval);

        Console.WriteLine("  2/3 Capturando fotogramas paralelos (8 cores, 8x1 bloques)...");
        new Par.SirdParallelEngine(new Par.SirdConfig(rows, cols, days, pInf, pRec, pDie, seed)).Run(
            cores: 8,
            onSnapshot: (day, grid, r, c, stats) =>
            {
                int diff = 0;
                if (rawSeqByDay.Remove(day, out var seqGrid))
                {
                    for (int i = 0; i < grid.Length; i++)
                        if (grid[i] != seqGrid[i]) diff++;
                }
                parFrames.Add((day, DownsampleGrid(grid, r, c, MapSize), stats, diff));
            },
            snapshotInterval: snapshotInterval);

        Console.WriteLine($"  3/3 Renderizando {seqFrames.Count} fotogramas con ImageSharp...");
        var family = SystemFonts.TryGet("Segoe UI", out var f) ? f : SystemFonts.Families.First();
        var fontTitle = family.CreateFont(14, FontStyle.Bold);
        var fontDay   = family.CreateFont(17, FontStyle.Bold);
        var fontSub   = family.CreateFont(11, FontStyle.Regular);
        var fontLabel = family.CreateFont(12, FontStyle.Bold);

        using var gif = new Image<Rgba32>(CanvasW, CanvasH, BgDark);
        gif.Metadata.GetGifMetadata().RepeatCount = 0; // Bucle infinito

        int previewIdx = seqFrames.Count * 62 / 100;

        for (int i = 0; i < seqFrames.Count; i++)
        {
            var (day, leftMap, seqStats) = seqFrames[i];
            var (_, rightMap, parStats, diff) = parFrames[i];

            using var frame = RenderFrame(day, days, leftMap, rightMap, seqStats, parStats, diff,
                fontTitle, fontDay, fontSub, fontLabel);

            frame.Frames.RootFrame.Metadata.GetGifMetadata().FrameDelay = (i == seqFrames.Count - 1) ? 180 : 7;
            gif.Frames.AddFrame(frame.Frames.RootFrame);

            if (previewPngPath is not null && i == previewIdx)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(previewPngPath))!);
                frame.SaveAsPng(previewPngPath);
            }
        }

        // Quitar el fotograma inicial vacío y guardar GIF
        gif.Frames.RemoveFrame(0);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(gifPath))!);
        gif.SaveAsGif(gifPath);

        double mb = new FileInfo(gifPath).Length / (1024.0 * 1024.0);
        Console.WriteLine($"  Animación guardada: {gifPath} ({mb:F2} MB, {seqFrames.Count} fotogramas, diff máximo={parFrames.Max(x => x.Diff)} celdas).\n");
    }

    private static Image<Rgba32> RenderFrame(
        int day, int totalDays, byte[] leftMap, byte[] rightMap,
        Seq.DailyStats seqStats, Par.DailyStats parStats, int diff,
        Font fontTitle, Font fontDay, Font fontSub, Font fontLabel)
    {
        var img = new Image<Rgba32>(CanvasW, CanvasH, BgDark);

        img.Mutate(ctx =>
        {
            // Barra superior y panel inferior HUD
            ctx.Fill(PanelBg, new RectangleF(0, 0, CanvasW, 46));
            ctx.Fill(BorderCol, new RectangleF(0, 46, CanvasW, 2));
            ctx.Fill(PanelBg, new RectangleF(16, 386, CanvasW - 32, 60));
            ctx.Draw(BorderCol, 1, new RectangleF(16, 386, CanvasW - 32, 60));

            // Marcos de los dos mapas
            ctx.Fill(BorderCol, new RectangleF(LeftMapX - 2, MapY - 2, MapSize + 4, MapSize + 4));
            ctx.Fill(BorderCol, new RectangleF(RightMapX - 2, MapY - 2, MapSize + 4, MapSize + 4));

            // Barra de progreso
            ctx.Fill(BgDark, new RectangleF(28, 394, CanvasW - 56, 6));
            float progW = (CanvasW - 56) * (day / (float)Math.Max(1, totalDays));
            ctx.Fill(BarBlue, new RectangleF(28, 394, progW, 6));

            // Textos cabecera y títulos de paneles
            ctx.DrawText("Simulación Monte-Carlo SIRD 2-D (1,000×1,000 = 1M)", fontTitle, Color.White, new PointF(16, 6));
            ctx.DrawText("Comparación Secuencial vs. Paralelo (8 bloques horizontales + ghost-cells)", fontSub, new Color(new Rgba32(148, 163, 184)), new PointF(16, 25));
            ctx.DrawText($"DÍA {day,3} / {totalDays}", fontDay, new Color(AccentCyan), new PointF(568, 12));

            ctx.DrawText("SECUENCIAL (1 núcleo)", fontLabel, Color.White, new PointF(LeftMapX, 56));
            ctx.DrawText("PARALELO (8 núcleos · 8×1 bloques)", fontLabel, new Color(AccentCyan), new PointF(RightMapX, 56));

            // Leyenda y métricas HUD
            ctx.Fill(ColorS, new RectangleF(28, 408, 10, 10));
            ctx.DrawText($"S: {seqStats.Susceptible:N0}", fontSub, Color.White, new PointF(43, 406));
            ctx.Fill(ColorI, new RectangleF(148, 408, 10, 10));
            ctx.DrawText($"I: {seqStats.Infected:N0}", fontSub, Color.White, new PointF(163, 406));
            ctx.Fill(ColorR, new RectangleF(260, 408, 10, 10));
            ctx.DrawText($"R: {seqStats.Recovered:N0}", fontSub, Color.White, new PointF(275, 406));
            ctx.Fill(ColorD, new RectangleF(382, 408, 10, 10));
            ctx.Draw(Color.Gray, 1, new RectangleF(382, 408, 10, 10));
            ctx.DrawText($"D: {seqStats.Dead:N0}", fontSub, Color.White, new PointF(397, 406));

            ctx.DrawText($"Acumulados: {parStats.CumulativeInfected:N0}", fontSub, new Color(AccentCyan), new PointF(28, 425));
            ctx.DrawText($"Rt: {parStats.EffectiveR:F2}", fontSub, new Color(AccentAmb), new PointF(220, 425));
            string diffMsg = diff == 0 ? "DIFF Seq vs. Par: 0 celdas (100% exacto)" : $"DIFF: {diff} celdas";
            ctx.DrawText(diffMsg, fontSub, new Color(diff == 0 ? AccentOk : ColorI), new PointF(382, 425));
        });

        // Pintar ambos mapas 300x300 directamente en los píxeles
        for (int y = 0; y < MapSize; y++)
        {
            for (int x = 0; x < MapSize; x++)
            {
                img[LeftMapX + x, MapY + y] = StateToColor(leftMap[y * MapSize + x]);
                img[RightMapX + x, MapY + y] = StateToColor(rightMap[y * MapSize + x]);
            }
        }

        // Líneas punteadas horizontales mostrando las 8 franjas paralelas (ghost-cells)
        for (int b = 1; b < 8; b++)
        {
            int ly = MapY + (b * MapSize) / 8;
            for (int x = 0; x < MapSize; x += 4)
            {
                img[RightMapX + x, ly] = BlockLine;
                if (x + 1 < MapSize) img[RightMapX + x + 1, ly] = BlockLine;
            }
        }

        return img;
    }

    private static Rgba32 StateToColor(byte s) => s switch
    {
        1 => ColorI,
        2 => ColorR,
        3 => ColorD,
        _ => ColorS
    };

    private static byte[] DownsampleGrid(byte[] grid, int rows, int cols, int outSize)
    {
        byte[] dst = new byte[outSize * outSize];
        for (int oy = 0; oy < outSize; oy++)
        {
            int r0 = (int)((long)oy * rows / outSize);
            int r1 = Math.Max(r0 + 1, (int)((long)(oy + 1) * rows / outSize));

            for (int ox = 0; ox < outSize; ox++)
            {
                int c0 = (int)((long)ox * cols / outSize);
                int c1 = Math.Max(c0 + 1, (int)((long)(ox + 1) * cols / outSize));

                int cI = 0, cD = 0, cR = 0, cS = 0;
                for (int r = r0; r < r1; r++)
                {
                    int rowOff = r * cols;
                    for (int c = c0; c < c1; c++)
                    {
                        switch (grid[rowOff + c])
                        {
                            case 1: cI++; break;
                            case 3: cD++; break;
                            case 2: cR++; break;
                            default: cS++; break;
                        }
                    }
                }

                dst[oy * outSize + ox] = cI > 0 ? (byte)1
                    : (cD >= cR && cD >= cS && cD > 0) ? (byte)3
                    : (cR >= cS) ? (byte)2 : (byte)0;
            }
        }
        return dst;
    }
}
