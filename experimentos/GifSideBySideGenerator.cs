using System.IO.Compression;
using Seq = MonteCarloSIR.Secuencial;
using Par = MonteCarloSIR.Paralelo;

namespace MonteCarloSIR.Experimentos;

/// <summary>
/// Genera una animación GIF89a (codificador LZW puro en C#, sin dependencias externas)
/// que compara lado a lado la evolución espacial del brote SIRD:
/// Izquierda: Secuencial (1 núcleo) | Derecha: Paralelo (8 núcleos, bloques 4x2 + ghost-cells).
/// También exporta un fotograma clave en formato PNG para inspección directa y uso en el informe.
/// </summary>
public static class GifSideBySideGenerator
{
    private const int CanvasW = 700;
    private const int CanvasH = 456;
    private const int MapSize = 300;
    private const int LeftMapX = 32;
    private const int RightMapX = 368;
    private const int MapY = 76;

    // Paleta fija de 16 colores (4 bits por píxel -> GIF muy liviano y nítido)
    private static readonly (byte R, byte G, byte B)[] Palette =
    [
        (15, 23, 42),    // 0: Fondo oscuro (#0F172A)
        (30, 41, 59),    // 1: Panel tarjeta (#1E293B)
        (51, 65, 85),    // 2: Borde panel (#334155)
        (100, 116, 139), // 3: Líneas de bloques 4x2 (#64748B)
        (248, 250, 252), // 4: Texto blanco (#F8FAFC)
        (148, 163, 184), // 5: Texto secundario (#94A3B8)
        (226, 232, 240), // 6: Susceptible S (#E2E8F0)
        (239, 68, 68),   // 7: Infectado I (#EF4444)
        (34, 197, 94),   // 8: Recuperado R (#22C55E)
        (17, 24, 39),    // 9: Muerto D (#111827)
        (56, 189, 248),  // 10: Acento cyan (#38BDF8)
        (245, 158, 11),  // 11: Acento ámbar (#F59E0B)
        (16, 185, 129),  // 12: Acento verde badge (#10B981)
        (37, 99, 235),   // 13: Barra progreso (#2563EB)
        (255, 255, 255), // 14: Blanco puro
        (0, 0, 0),       // 15: Negro puro
    ];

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
        var seqFrames = new List<(int Day, byte[] Downsampled, Seq.DailyStats Stats, byte[] RawSampleHash)>();
        var parFrames = new List<(int Day, byte[] Downsampled, Par.DailyStats Stats, byte[] RawSampleHash)>();
        var diffPerFrame = new List<int>();
        var rawSeqByDay = new Dictionary<int, byte[]>();

        var seqCfg = new Seq.SirdConfig(rows, cols, days, pInf, pRec, pDie, seed);
        var parCfg = new Par.SirdConfig(rows, cols, days, pInf, pRec, pDie, seed);

        Console.WriteLine("  1/3 Capturando fotogramas de la corrida secuencial...");
        new Seq.SirdSequentialEngine(seqCfg).Run(
            onSnapshot: (day, grid, r, c, stats) =>
            {
                seqFrames.Add((day, DownsampleGrid(grid, r, c, MapSize), stats, Array.Empty<byte>()));
                // Guardar copia ligera para medir diff exacto contra paralelo en cada fotograma
                rawSeqByDay[day] = grid;
            },
            snapshotInterval: snapshotInterval);

        Console.WriteLine("  2/3 Capturando fotogramas de la corrida paralela (8 cores, 4x2 bloques)...");
        new Par.SirdParallelEngine(parCfg).Run(
            cores: 8,
            onSnapshot: (day, grid, r, c, stats) =>
            {
                int diff = 0;
                if (rawSeqByDay.TryGetValue(day, out var seqGrid))
                {
                    for (int i = 0; i < grid.Length; i++)
                        if (grid[i] != seqGrid[i]) diff++;
                    rawSeqByDay.Remove(day); // Liberar memoria inmediatamente
                }
                diffPerFrame.Add(diff);
                parFrames.Add((day, DownsampleGrid(grid, r, c, MapSize), stats, Array.Empty<byte>()));
            },
            snapshotInterval: snapshotInterval);

        Console.WriteLine($"  3/3 Codificando {seqFrames.Count} fotogramas en GIF89a ({CanvasW}x{CanvasH})...");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(gifPath))!);

        using var fs = File.Create(gifPath);
        WriteGifHeader(fs, CanvasW, CanvasH);

        byte[] framePixels = new byte[CanvasW * CanvasH];
        int previewIdx = seqFrames.Count * 62 / 100; // ~Día 225-235 cerca del pico epidémico

        for (int f = 0; f < seqFrames.Count; f++)
        {
            var (day, leftMap, seqStats, _) = seqFrames[f];
            var (_, rightMap, parStats, _) = parFrames[f];
            int diff = diffPerFrame[f];

            RenderFrame(framePixels, day, days, leftMap, rightMap, seqStats, parStats, diff);

            ushort delayCs = (f == seqFrames.Count - 1) ? (ushort)180 : (ushort)7; // 70 ms por frame, 1.8 s pausa final
            WriteGifFrame(fs, framePixels, CanvasW, CanvasH, delayCs);

            if (previewPngPath is not null && f == previewIdx)
            {
                SaveIndexedPng(previewPngPath, framePixels, CanvasW, CanvasH);
            }
        }

        fs.WriteByte(0x3B); // GIF Trailer
        fs.Flush();
        double mb = new FileInfo(gifPath).Length / (1024.0 * 1024.0);
        Console.WriteLine($"  Animación guardada: {gifPath} ({mb:F2} MB, {seqFrames.Count} fotogramas, diff máximo={diffPerFrame.Max()} celdas).\n");
    }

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

                // Priorizar infectados para que el frente de onda activo se vea nítido y sin aliasing
                if (cI > 0) dst[oy * outSize + ox] = 7;       // Infectado (Rojo)
                else if (cD >= cR && cD >= cS && cD > 0) dst[oy * outSize + ox] = 9; // Muerto (Negro)
                else if (cR >= cS) dst[oy * outSize + ox] = 8; // Recuperado (Verde)
                else dst[oy * outSize + ox] = 6;               // Susceptible (Gris claro)
            }
        }
        return dst;
    }

    private static void RenderFrame(
        byte[] buf,
        int day,
        int totalDays,
        byte[] leftMap,
        byte[] rightMap,
        Seq.DailyStats seqStats,
        Par.DailyStats parStats,
        int diffCells)
    {
        Array.Fill(buf, (byte)0);

        // Barra superior
        FillRect(buf, 0, 0, CanvasW, 44, 1);
        FillRect(buf, 0, 44, CanvasW, 2, 2);
        DrawText(buf, "SIMULACION MONTE-CARLO SIRD 2-D (1000X1000 = 1M)", 16, 10, 4, 1);
        DrawText(buf, $"DIA {day,3} / {totalDays}", 530, 10, 10, 2);
        DrawText(buf, "COMPARACION SECUENCIAL VS. PARALELO (BLOQUES 4X2 + GHOST-CELLS)", 16, 28, 5, 1);

        // Etiquetas de paneles
        DrawText(buf, "SECUENCIAL (1 NUCLEO)", LeftMapX, 58, 4, 1);
        DrawText(buf, "PARALELO (8 NUCLEOS: BLOQUES 4X2)", RightMapX, 58, 10, 1);

        // Marcos de mapas
        FillRect(buf, LeftMapX - 2, MapY - 2, MapSize + 4, MapSize + 4, 2);
        FillRect(buf, RightMapX - 2, MapY - 2, MapSize + 4, MapSize + 4, 2);

        // Copiar mapa izquierdo y derecho
        for (int y = 0; y < MapSize; y++)
        {
            Buffer.BlockCopy(leftMap, y * MapSize, buf, (MapY + y) * CanvasW + LeftMapX, MapSize);
            Buffer.BlockCopy(rightMap, y * MapSize, buf, (MapY + y) * CanvasW + RightMapX, MapSize);
        }

        // Superponer líneas punteadas sutiles de la partición 4x2 en el mapa paralelo (derecho)
        for (int br = 1; br < 4; br++)
        {
            int ly = MapY + (br * MapSize) / 4;
            for (int x = 0; x < MapSize; x += 4)
            {
                buf[ly * CanvasW + RightMapX + x] = 3;
                if (x + 1 < MapSize) buf[ly * CanvasW + RightMapX + x + 1] = 3;
            }
        }
        int midColX = RightMapX + MapSize / 2;
        for (int y = 0; y < MapSize; y += 4)
        {
            buf[(MapY + y) * CanvasW + midColX] = 3;
            if (y + 1 < MapSize) buf[(MapY + y + 1) * CanvasW + midColX] = 3;
        }

        // Panel inferior HUD
        int hudY = 386;
        FillRect(buf, 16, hudY, CanvasW - 32, 60, 1);
        DrawRectOutline(buf, 16, hudY, CanvasW - 32, 60, 2);

        // Barra de progreso de días
        int barX = 28, barY = hudY + 8, barW = CanvasW - 56, barH = 6;
        FillRect(buf, barX, barY, barW, barH, 0);
        int fillW = (int)((long)day * barW / Math.Max(1, totalDays));
        FillRect(buf, barX, barY, fillW, barH, 13);

        // Leyenda de estados
        int legY = hudY + 22;
        FillRect(buf, 28, legY, 10, 10, 6);  DrawText(buf, $"S: {seqStats.Susceptible,7:N0}", 43, legY + 2, 4, 1);
        FillRect(buf, 148, legY, 10, 10, 7); DrawText(buf, $"I: {seqStats.Infected,7:N0}", 163, legY + 2, 4, 1);
        FillRect(buf, 264, legY, 10, 10, 8); DrawText(buf, $"R: {seqStats.Recovered,7:N0}", 279, legY + 2, 4, 1);
        FillRect(buf, 384, legY, 10, 10, 9); DrawRectOutline(buf, 384, legY, 10, 10, 5);
        DrawText(buf, $"D: {seqStats.Dead,6:N0}", 399, legY + 2, 4, 1);

        // Segunda línea HUD: acumulados, Rt y verificador de equivalencia
        int row2Y = hudY + 42;
        DrawText(buf, $"ACUMULADOS: {parStats.CumulativeInfected:N0}", 28, row2Y, 10, 1);
        DrawText(buf, $"RT: {parStats.EffectiveR:F2}", 248, row2Y, 11, 1);
        string diffText = diffCells == 0 ? "DIFF SEQ VS PAR: 0 CELDAS (EXACTO)" : $"DIFF: {diffCells} CELDAS";
        DrawText(buf, diffText, 368, row2Y, diffCells == 0 ? (byte)12 : (byte)7, 1);
    }

    private static void FillRect(byte[] buf, int x, int y, int w, int h, byte color)
    {
        int x0 = Math.Max(0, x);
        int y0 = Math.Max(0, y);
        int x1 = Math.Min(CanvasW, x + w);
        int y1 = Math.Min(CanvasH, y + h);
        for (int py = y0; py < y1; py++)
        {
            Array.Fill(buf, color, py * CanvasW + x0, x1 - x0);
        }
    }

    private static void DrawRectOutline(byte[] buf, int x, int y, int w, int h, byte color)
    {
        FillRect(buf, x, y, w, 1, color);
        FillRect(buf, x, y + h - 1, w, 1, color);
        FillRect(buf, x, y, 1, h, color);
        FillRect(buf, x + w - 1, y, 1, h, color);
    }

    // ==================== FUENTE BITMAP 5x7 INTEGRADA ====================
    private static void DrawText(byte[] buf, string text, int x, int y, byte color, int scale)
    {
        int cursorX = x;
        foreach (char raw in text)
        {
            char ch = char.ToUpperInvariant(raw);
            byte[] glyph = GetGlyph(ch);
            for (int row = 0; row < 7; row++)
            {
                byte bits = glyph[row];
                for (int col = 0; col < 5; col++)
                {
                    if ((bits & (1 << (4 - col))) != 0)
                    {
                        FillRect(buf, cursorX + col * scale, y + row * scale, scale, scale, color);
                    }
                }
            }
            cursorX += 6 * scale;
        }
    }

    private static byte[] GetGlyph(char c) => c switch
    {
        'A' => [0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        'B' => [0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E],
        'C' => [0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E],
        'D' => [0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C],
        'E' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F],
        'F' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10],
        'G' => [0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0E],
        'H' => [0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        'I' => [0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E],
        'J' => [0x07, 0x02, 0x02, 0x02, 0x12, 0x12, 0x0C],
        'K' => [0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11],
        'L' => [0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F],
        'M' => [0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11],
        'N' => [0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11],
        'O' => [0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        'P' => [0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10],
        'Q' => [0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D],
        'R' => [0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11],
        'S' => [0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E],
        'T' => [0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04],
        'U' => [0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        'V' => [0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04],
        'W' => [0x11, 0x11, 0x11, 0x15, 0x15, 0x1B, 0x11],
        'X' => [0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11],
        'Y' => [0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, 0x04],
        'Z' => [0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F],
        '0' => [0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E],
        '1' => [0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E],
        '2' => [0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F],
        '3' => [0x1E, 0x01, 0x01, 0x0E, 0x01, 0x01, 0x1E],
        '4' => [0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02],
        '5' => [0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E],
        '6' => [0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E],
        '7' => [0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08],
        '8' => [0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E],
        '9' => [0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C],
        ':' => [0x00, 0x04, 0x04, 0x00, 0x04, 0x04, 0x00],
        '.' => [0x00, 0x00, 0x00, 0x00, 0x00, 0x0C, 0x0C],
        ',' => [0x00, 0x00, 0x00, 0x00, 0x04, 0x04, 0x08],
        '-' => [0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00],
        '+' => [0x00, 0x04, 0x04, 0x1F, 0x04, 0x04, 0x00],
        '=' => [0x00, 0x00, 0x1F, 0x00, 0x1F, 0x00, 0x00],
        '/' => [0x01, 0x02, 0x02, 0x04, 0x08, 0x08, 0x10],
        '(' => [0x02, 0x04, 0x08, 0x08, 0x08, 0x04, 0x02],
        ')' => [0x08, 0x04, 0x02, 0x02, 0x02, 0x04, 0x08],
        '%' => [0x18, 0x19, 0x02, 0x04, 0x08, 0x13, 0x03],
        _ => [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00],
    };

    // ==================== CODIFICADOR GIF89a + LZW PURO ====================
    private static void WriteGifHeader(Stream s, int width, int height)
    {
        // "GIF89a"
        s.Write("GIF89a"u8);
        WriteUInt16LE(s, (ushort)width);
        WriteUInt16LE(s, (ushort)height);
        // Global Color Table Flag (1), Color Res (3 -> 4bit), Sort (0), Size of GCT (3 -> 2^(3+1) = 16 colores)
        s.WriteByte(0b1_011_0_011);
        s.WriteByte(0); // Background color index
        s.WriteByte(0); // Pixel aspect ratio

        // Global Color Table (16 * 3 bytes)
        for (int i = 0; i < 16; i++)
        {
            var (r, g, b) = Palette[i];
            s.WriteByte(r);
            s.WriteByte(g);
            s.WriteByte(b);
        }

        // NETSCAPE2.0 Application Extension (bucle infinito)
        s.Write([0x21, 0xFF, 0x0B]);
        s.Write("NETSCAPE2.0"u8);
        s.Write([0x03, 0x01, 0x00, 0x00, 0x00]);
    }

    private static void WriteGifFrame(Stream s, byte[] indices, int width, int height, ushort delayCs)
    {
        // Graphic Control Extension
        s.Write([0x21, 0xF9, 0x04, 0x00]);
        WriteUInt16LE(s, delayCs);
        s.Write([0x00, 0x00]);

        // Image Descriptor
        s.WriteByte(0x2C);
        WriteUInt16LE(s, 0);
        WriteUInt16LE(s, 0);
        WriteUInt16LE(s, (ushort)width);
        WriteUInt16LE(s, (ushort)height);
        s.WriteByte(0x00); // Sin tabla local, sin entrelazado

        // LZW Minimum Code Size = 4 (para 16 colores)
        const int minCodeSize = 4;
        s.WriteByte(minCodeSize);

        LzwCompressToSubBlocks(s, indices, minCodeSize);
        s.WriteByte(0x00); // Block terminator
    }

    private static void LzwCompressToSubBlocks(Stream output, byte[] pixels, int minCodeSize)
    {
        const int maxTableSize = 4096;
        int clearCode = 1 << minCodeSize;
        int eoiCode = clearCode + 1;
        int nextCode = eoiCode + 1;
        int codeSize = minCodeSize + 1;

        // Tabla trie plana [code * 16 + symbol] -> nextCode (solo 4096 * 16 = 65536 ints = 256 KB!)
        int[] trie = new int[maxTableSize * 16];
        Array.Fill(trie, -1);

        byte[] subBlock = new byte[255];
        int subPos = 0;
        uint bitBuf = 0;
        int bitCount = 0;

        void FlushSubBlock()
        {
            if (subPos > 0)
            {
                output.WriteByte((byte)subPos);
                output.Write(subBlock, 0, subPos);
                subPos = 0;
            }
        }

        void EmitCode(int code)
        {
            bitBuf |= (uint)code << bitCount;
            bitCount += codeSize;
            while (bitCount >= 8)
            {
                subBlock[subPos++] = (byte)(bitBuf & 0xFF);
                if (subPos == 255) FlushSubBlock();
                bitBuf >>= 8;
                bitCount -= 8;
            }
        }

        EmitCode(clearCode);

        int prefix = pixels[0] & 0x0F;
        for (int i = 1; i < pixels.Length; i++)
        {
            int sym = pixels[i] & 0x0F;
            int idx = (prefix << 4) | sym;
            int found = trie[idx];
            if (found != -1)
            {
                prefix = found;
            }
            else
            {
                EmitCode(prefix);
                if (nextCode < maxTableSize)
                {
                    trie[idx] = nextCode++;
                    if (nextCode > (1 << codeSize) && codeSize < 12)
                    {
                        codeSize++;
                    }
                }
                else
                {
                    EmitCode(clearCode);
                    Array.Fill(trie, -1);
                    nextCode = eoiCode + 1;
                    codeSize = minCodeSize + 1;
                }
                prefix = sym;
            }
        }

        EmitCode(prefix);
        EmitCode(eoiCode);

        if (bitCount > 0)
        {
            subBlock[subPos++] = (byte)(bitBuf & 0xFF);
        }
        FlushSubBlock();
    }

    // ==================== GUARDAR PREVIEW PNG PURO (SIN DEPENDENCIAS) ====================
    private static void SaveIndexedPng(string path, byte[] pixels, int width, int height)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        fs.Write([137, 80, 78, 71, 13, 10, 26, 10]); // PNG signature

        // IHDR: RGB 8-bit (color type 2)
        byte[] ihdr = new byte[13];
        WriteUInt32BE(ihdr, 0, (uint)width);
        WriteUInt32BE(ihdr, 4, (uint)height);
        ihdr[8] = 8; ihdr[9] = 2; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        WritePngChunk(fs, "IHDR"u8, ihdr);

        // IDAT
        byte[] raw = new byte[height * (1 + width * 3)];
        for (int y = 0; y < height; y++)
        {
            int rowOff = y * (1 + width * 3);
            raw[rowOff] = 0; // Filter None
            for (int x = 0; x < width; x++)
            {
                var (r, g, b) = Palette[pixels[y * width + x] & 0x0F];
                int p = rowOff + 1 + x * 3;
                raw[p] = r; raw[p + 1] = g; raw[p + 2] = b;
            }
        }
        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw, 0, raw.Length);
        }
        WritePngChunk(fs, "IDAT"u8, ms.ToArray());
        WritePngChunk(fs, "IEND"u8, Array.Empty<byte>());
    }

    private static void WritePngChunk(Stream s, ReadOnlySpan<byte> type, byte[] data)
    {
        byte[] lenBuf = new byte[4];
        WriteUInt32BE(lenBuf, 0, (uint)data.Length);
        s.Write(lenBuf);
        s.Write(type);
        if (data.Length > 0) s.Write(data);

        uint crc = Crc32(type, data);
        byte[] crcBuf = new byte[4];
        WriteUInt32BE(crcBuf, 0, crc);
        s.Write(crcBuf);
    }

    private static uint Crc32(ReadOnlySpan<byte> type, byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in type) crc = UpdateCrc(crc, b);
        foreach (byte b in data) crc = UpdateCrc(crc, b);
        return crc ^ 0xFFFFFFFF;
    }

    private static uint UpdateCrc(uint crc, byte b)
    {
        crc ^= b;
        for (int i = 0; i < 8; i++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320U : crc >> 1;
        return crc;
    }

    private static void WriteUInt16LE(Stream s, ushort val)
    {
        s.WriteByte((byte)(val & 0xFF));
        s.WriteByte((byte)(val >> 8));
    }

    private static void WriteUInt32BE(byte[] buf, int offset, uint val)
    {
        buf[offset] = (byte)(val >> 24);
        buf[offset + 1] = (byte)(val >> 16);
        buf[offset + 2] = (byte)(val >> 8);
        buf[offset + 3] = (byte)(val & 0xFF);
    }
}
