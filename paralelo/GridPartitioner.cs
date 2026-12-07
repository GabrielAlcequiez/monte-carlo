namespace MonteCarloSIR.Paralelo;

/// <summary>
/// Describe un bloque horizontal (franja de filas) resultante de dividir la grilla global.
/// Al dividir en franjas horizontales (P × 1), cada bloque solo comparte fronteras con su
/// bloque superior (NorthId) y su bloque inferior (SouthId).
/// </summary>
public readonly record struct BlockDescriptor(
    int BlockId,
    int RowStart,
    int RowCount,
    int ColCount,
    int NorthId,
    int SouthId
);

/// <summary>
/// Divide la grilla (Rows × Cols) en 'cores' bloques horizontales equilibrados.
/// </summary>
public static class GridPartitioner
{
    public static BlockDescriptor[] Partition(int rows, int cols, int cores)
    {
        int count = Math.Max(1, Math.Min(cores, rows));
        var blocks = new BlockDescriptor[count];

        for (int b = 0; b < count; b++)
        {
            int start = (int)((long)b * rows / count);
            int end = (int)((long)(b + 1) * rows / count);

            blocks[b] = new BlockDescriptor(
                BlockId: b,
                RowStart: start,
                RowCount: end - start,
                ColCount: cols,
                NorthId: b > 0 ? b - 1 : -1,
                SouthId: b < count - 1 ? b + 1 : -1
            );
        }

        return blocks;
    }
}
