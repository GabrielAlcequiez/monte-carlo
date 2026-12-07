namespace MonteCarloSIR.Paralelo;

/// <summary>
/// Metadatos de un sub-bloque 2-D resultante de particionar la grilla global.
/// </summary>
public sealed class BlockDescriptor
{
    public int BlockId { get; init; }
    public int BlockRow { get; init; }
    public int BlockCol { get; init; }

    public int RowStart { get; init; } // Inclusive en coordenadas globales
    public int RowCount { get; init; }
    public int ColStart { get; init; } // Inclusive en coordenadas globales
    public int ColCount { get; init; }

    // Índices de los 8 bloques vecinos (-1 si está en el borde externo del dominio)
    public int NorthId { get; init; } = -1;
    public int SouthId { get; init; } = -1;
    public int WestId { get; init; } = -1;
    public int EastId { get; init; } = -1;
    public int NorthWestId { get; init; } = -1;
    public int NorthEastId { get; init; } = -1;
    public int SouthWestId { get; init; } = -1;
    public int SouthEastId { get; init; } = -1;
}

/// <summary>
/// Divide la grilla 2-D (Rows × Cols) en una malla equilibrada de bloques (BlockRows × BlockCols)
/// para minimizar el perímetro relativo (ghost-cells) respecto al área interior.
/// </summary>
public static class GridPartitioner
{
    public static (int BlockRows, int BlockCols) ChooseBlockGrid(int cores)
    {
        if (cores <= 1) return (1, 1);

        int bestR = 1;
        int bestC = cores;
        int bestDiff = int.MaxValue;

        for (int r = 1; r * r <= cores; r++)
        {
            if (cores % r == 0)
            {
                int c = cores / r;
                int diff = Math.Abs(c - r);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    // Preferir más particiones en filas (c >= r o r >= c); filas contiguas favorecen BlockCopy horizontal
                    bestR = c;
                    bestC = r;
                }
            }
        }
        return (bestR, bestC);
    }

    public static (BlockDescriptor[] Blocks, int BlockRows, int BlockCols) Partition(int rows, int cols, int cores)
    {
        var (blockRows, blockCols) = ChooseBlockGrid(cores);
        var blocks = new BlockDescriptor[blockRows * blockCols];

        int[] rowStarts = new int[blockRows + 1];
        for (int br = 0; br <= blockRows; br++)
            rowStarts[br] = (int)((long)br * rows / blockRows);

        int[] colStarts = new int[blockCols + 1];
        for (int bc = 0; bc <= blockCols; bc++)
            colStarts[bc] = (int)((long)bc * cols / blockCols);

        int IdOf(int br, int bc) =>
            (br >= 0 && br < blockRows && bc >= 0 && bc < blockCols)
                ? br * blockCols + bc
                : -1;

        for (int br = 0; br < blockRows; br++)
        {
            for (int bc = 0; bc < blockCols; bc++)
            {
                int id = br * blockCols + bc;
                blocks[id] = new BlockDescriptor
                {
                    BlockId = id,
                    BlockRow = br,
                    BlockCol = bc,
                    RowStart = rowStarts[br],
                    RowCount = rowStarts[br + 1] - rowStarts[br],
                    ColStart = colStarts[bc],
                    ColCount = colStarts[bc + 1] - colStarts[bc],
                    NorthId = IdOf(br - 1, bc),
                    SouthId = IdOf(br + 1, bc),
                    WestId = IdOf(br, bc - 1),
                    EastId = IdOf(br, bc + 1),
                    NorthWestId = IdOf(br - 1, bc - 1),
                    NorthEastId = IdOf(br - 1, bc + 1),
                    SouthWestId = IdOf(br + 1, bc - 1),
                    SouthEastId = IdOf(br + 1, bc + 1),
                };
            }
        }

        return (blocks, blockRows, blockCols);
    }
}
