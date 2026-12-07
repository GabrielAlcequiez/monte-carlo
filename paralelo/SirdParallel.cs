using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MonteCarloSIR.Paralelo;

public static class CellState
{
    public const byte Susceptible = 0;
    public const byte Infected = 1;
    public const byte Recovered = 2;
    public const byte Dead = 3;
}

public sealed record SirdConfig(
    int Rows = 1000,
    int Cols = 1000,
    int Days = 365,
    double PInfect = 0.12,
    double PRecover = 0.08,
    double PDie = 0.005,
    ulong Seed = 20260412UL
)
{
    public double TheoreticalMeanFieldR0 => (8.0 * PInfect) / (PRecover + PDie);
}

public readonly record struct DailyStats(
    int Day,
    long Susceptible,
    long Infected,
    long Recovered,
    long Dead,
    long NewInfections,
    long NewRecovered,
    long NewDeaths,
    long CumulativeInfected,
    double EffectiveR
);

public readonly record struct PhaseTimings(
    double TotalMs,
    double HaloExchangeMs,
    double ComputeMs,
    double ReduceMs
);

public sealed class ParallelRunResult
{
    public required SirdConfig Config { get; init; }
    public required int Cores { get; init; }
    public required int BlockCount { get; init; }
    public required byte[] FinalGrid { get; init; }
    public required DailyStats[] History { get; init; }
    public required double EmpiricalR0 { get; init; }
    public required PhaseTimings Timings { get; init; }
    public required long PeakInfected { get; init; }
    public required int PeakDay { get; init; }
}

/// <summary>
/// Memoria local de un bloque con 1 fila fantasma arriba (r = 0) y 1 fila fantasma abajo (r = RowCount + 1),
/// más 1 columna de borde fijo a cada lado para simplificar la vecindad de Moore sin 'if' de límites.
/// </summary>
internal sealed class BlockBuffer
{
    public readonly BlockDescriptor Desc;
    public readonly int Stride;
    public byte[] Current;
    public byte[] Next;

    public BlockBuffer(BlockDescriptor desc)
    {
        Desc = desc;
        Stride = desc.ColCount + 2;
        int total = (desc.RowCount + 2) * Stride;
        Current = new byte[total];
        Next = new byte[total];
    }

    public void Swap() => (Current, Next) = (Next, Current);
}

/// <summary>
/// Motor paralelo simplificado y legible del modelo SIRD 2-D:
/// 1. Divide la grilla en P bloques horizontales con memoria local independiente.
/// 2. Cada día intercambia ghost-cells (fila superior e inferior) en paralelo con Parallel.For.
/// 3. Actualiza todos los bloques en paralelo y consolida las estadísticas globales con reducción en árbol.
/// </summary>
public sealed class SirdParallelEngine
{
    private readonly SirdConfig _config;
    private readonly double[] _infectProbByNeighbors;

    public SirdParallelEngine(SirdConfig config)
    {
        if (config.Rows <= 0 || config.Cols <= 0)
            throw new ArgumentOutOfRangeException(nameof(config), "Dimensiones inválidas.");
        if (config.PRecover + config.PDie > 1.0 + 1e-12)
            throw new ArgumentException("PRecover + PDie no puede exceder 1.0.");

        _config = config;
        _infectProbByNeighbors = new double[9];
        for (int k = 0; k <= 8; k++)
            _infectProbByNeighbors[k] = 1.0 - Math.Pow(1.0 - config.PInfect, k);
    }

    public static byte[] CreateInitialGrid(int rows, int cols)
    {
        byte[] grid = new byte[rows * cols];

        if (rows < 100 || cols < 100)
        {
            grid[(rows / 2) * cols + (cols / 2)] = CellState.Infected;
            return grid;
        }

        (double ry, double rx)[] foci =
        [
            (0.18, 0.20), (0.22, 0.52), (0.16, 0.82),
            (0.42, 0.14), (0.48, 0.38), (0.45, 0.66), (0.40, 0.88),
            (0.72, 0.24), (0.68, 0.50), (0.76, 0.78),
            (0.86, 0.40), (0.85, 0.65)
        ];

        foreach (var (ry, rx) in foci)
        {
            int cr = Math.Clamp((int)(rows * ry), 1, rows - 2);
            int cc = Math.Clamp((int)(cols * rx), 1, cols - 2);
            for (int dr = -1; dr <= 1; dr++)
                for (int dc = -1; dc <= 1; dc++)
                    grid[(cr + dr) * cols + (cc + dc)] = CellState.Infected;
        }

        return grid;
    }

    public ParallelRunResult Run(
        int cores,
        byte[]? initialGrid = null,
        Action<int, byte[], int, int, DailyStats>? onSnapshot = null,
        int snapshotInterval = 0)
    {
        if (cores < 1) throw new ArgumentOutOfRangeException(nameof(cores));

        int rows = _config.Rows;
        int cols = _config.Cols;
        byte[] source = initialGrid ?? CreateInitialGrid(rows, cols);

        // 1. Particionar la grilla en bloques y cargar sus búferes locales
        var descriptors = GridPartitioner.Partition(rows, cols, cores);
        int blockCount = descriptors.Length;
        var buffers = new BlockBuffer[blockCount];
        long initS = 0, initI = 0, initR = 0, initD = 0;

        for (int b = 0; b < blockCount; b++)
        {
            var buf = new BlockBuffer(descriptors[b]);
            buffers[b] = buf;
            var d = descriptors[b];

            for (int lr = 0; lr < d.RowCount; lr++)
            {
                int srcOff = (d.RowStart + lr) * cols;
                int dstOff = (lr + 1) * buf.Stride + 1;
                Buffer.BlockCopy(source, srcOff, buf.Current, dstOff, cols);

                for (int c = 0; c < cols; c++)
                {
                    switch (source[srcOff + c])
                    {
                        case CellState.Susceptible: initS++; break;
                        case CellState.Infected: initI++; break;
                        case CellState.Recovered: initR++; break;
                        case CellState.Dead: initD++; break;
                    }
                }
            }
        }

        var history = new DailyStats[_config.Days + 1];
        long cumulativeInfected = initI;
        history[0] = new DailyStats(0, initS, initI, initR, initD, 0, 0, 0, cumulativeInfected, 0.0);

        if (onSnapshot is not null && snapshotInterval > 0)
            onSnapshot(0, AssembleGlobalGrid(buffers, rows, cols), rows, cols, history[0]);

        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = cores };
        var partials = new BlockDailyPartial[blockCount];

        double removalRate = _config.PRecover + _config.PDie;
        double totalPop = (double)rows * cols;
        long prevInfected = initI;
        long peakInfected = initI;
        int peakDay = 0;
        double r0Num = 0.0, r0Den = 0.0;

        long haloTicks = 0, computeTicks = 0, reduceTicks = 0;
        var swTotal = Stopwatch.StartNew();

        // 2. Ciclo principal de 365 días
        for (int day = 1; day <= _config.Days; day++)
        {
            // FASE 1: Intercambio de ghost-cells (solo fila Norte y fila Sur con Buffer.BlockCopy)
            long t0 = Stopwatch.GetTimestamp();
            if (blockCount > 1)
            {
                Parallel.For(0, blockCount, parallelOptions, b => ExchangeGhostCells(buffers[b], buffers));
            }
            long t1 = Stopwatch.GetTimestamp();

            // FASE 2: Actualización diaria de cada bloque en paralelo
            int currentDay = day;
            if (blockCount == 1)
            {
                partials[0] = UpdateBlock(buffers[0], currentDay);
            }
            else
            {
                Parallel.For(0, blockCount, parallelOptions, b =>
                {
                    partials[b] = UpdateBlock(buffers[b], currentDay);
                });
            }
            long t2 = Stopwatch.GetTimestamp();

            // FASE 3: Intercambio O(1) de búferes + Reducción paralela en árbol binario
            for (int b = 0; b < blockCount; b++)
                buffers[b].Swap();

            var total = ParallelReducer.TreeReduce(partials, parallelOptions);
            long t3 = Stopwatch.GetTimestamp();

            haloTicks += (t1 - t0);
            computeTicks += (t2 - t1);
            reduceTicks += (t3 - t2);

            // Actualizar acumulados y R0 / Rt globales
            cumulativeInfected += total.NewInfections;
            double effectiveR = (prevInfected > 0 && removalRate > 0.0)
                ? total.NewInfections / (prevInfected * removalRate)
                : 0.0;

            if (day <= 25 && prevInfected > 0 && (total.Susceptible / totalPop) >= 0.90)
            {
                r0Num += total.NewInfections;
                r0Den += prevInfected * removalRate;
            }

            if (total.Infected > peakInfected)
            {
                peakInfected = total.Infected;
                peakDay = day;
            }

            var stats = new DailyStats(
                day, total.Susceptible, total.Infected, total.Recovered, total.Dead,
                total.NewInfections, total.NewRecovered, total.NewDeaths,
                cumulativeInfected, effectiveR);

            history[day] = stats;
            prevInfected = total.Infected;

            if (onSnapshot is not null && snapshotInterval > 0 && (day % snapshotInterval == 0 || day == _config.Days))
                onSnapshot(day, AssembleGlobalGrid(buffers, rows, cols), rows, cols, stats);
        }

        swTotal.Stop();
        double toMs = 1000.0 / Stopwatch.Frequency;

        return new ParallelRunResult
        {
            Config = _config,
            Cores = cores,
            BlockCount = blockCount,
            FinalGrid = AssembleGlobalGrid(buffers, rows, cols),
            History = history,
            EmpiricalR0 = r0Den > 0.0 ? r0Num / r0Den : 0.0,
            Timings = new PhaseTimings(
                TotalMs: swTotal.Elapsed.TotalMilliseconds,
                HaloExchangeMs: haloTicks * toMs,
                ComputeMs: computeTicks * toMs,
                ReduceMs: reduceTicks * toMs),
            PeakInfected = peakInfected,
            PeakDay = peakDay
        };
    }

    /// <summary>
    /// Copia la última fila interior del vecino Norte en nuestra fila fantasma 0,
    /// y la primera fila interior del vecino Sur en nuestra fila fantasma (RowCount + 1).
    /// </summary>
    private static void ExchangeGhostCells(BlockBuffer myBuf, BlockBuffer[] all)
    {
        var d = myBuf.Desc;
        int stride = myBuf.Stride;

        if (d.NorthId >= 0)
        {
            var north = all[d.NorthId];
            Buffer.BlockCopy(north.Current, north.Desc.RowCount * stride + 1, myBuf.Current, 1, d.ColCount);
        }

        if (d.SouthId >= 0)
        {
            var south = all[d.SouthId];
            Buffer.BlockCopy(south.Current, 1 * stride + 1, myBuf.Current, (d.RowCount + 1) * stride + 1, d.ColCount);
        }
    }

    /// <summary>
    /// Actualiza todas las celdas interiores de un bloque para el día indicado y devuelve sus totales locales.
    /// </summary>
    private BlockDailyPartial UpdateBlock(BlockBuffer buf, int day)
    {
        var desc = buf.Desc;
        int localRows = desc.RowCount;
        int cols = desc.ColCount;
        int stride = buf.Stride;
        int rowStart = desc.RowStart;

        byte[] current = buf.Current;
        byte[] next = buf.Next;
        double[] infectProb = _infectProbByNeighbors;
        double pDie = _config.PDie;
        double pDiePlusRec = _config.PDie + _config.PRecover;
        ulong seed = _config.Seed;

        var local = new BlockDailyPartial();

        for (int lr = 1; lr <= localRows; lr++)
        {
            int rowOff = lr * stride;
            int upOff = rowOff - stride;
            int downOff = rowOff + stride;
            int globalRow = rowStart + (lr - 1);

            for (int c = 1; c <= cols; c++)
            {
                int idx = rowOff + c;
                byte state = current[idx];

                if (state == CellState.Susceptible)
                {
                    int k =
                        (current[upOff + c - 1] == CellState.Infected ? 1 : 0) +
                        (current[upOff + c] == CellState.Infected ? 1 : 0) +
                        (current[upOff + c + 1] == CellState.Infected ? 1 : 0) +
                        (current[idx - 1] == CellState.Infected ? 1 : 0) +
                        (current[idx + 1] == CellState.Infected ? 1 : 0) +
                        (current[downOff + c - 1] == CellState.Infected ? 1 : 0) +
                        (current[downOff + c] == CellState.Infected ? 1 : 0) +
                        (current[downOff + c + 1] == CellState.Infected ? 1 : 0);

                    if (k > 0 && FastRng.NextDouble(seed, day, globalRow, c - 1) < infectProb[k])
                    {
                        next[idx] = CellState.Infected;
                        local.Infected++;
                        local.NewInfections++;
                    }
                    else
                    {
                        next[idx] = CellState.Susceptible;
                        local.Susceptible++;
                    }
                }
                else if (state == CellState.Infected)
                {
                    double u = FastRng.NextDouble(seed, day, globalRow, c - 1);
                    if (u < pDie)
                    {
                        next[idx] = CellState.Dead;
                        local.Dead++;
                        local.NewDeaths++;
                    }
                    else if (u < pDiePlusRec)
                    {
                        next[idx] = CellState.Recovered;
                        local.Recovered++;
                        local.NewRecovered++;
                    }
                    else
                    {
                        next[idx] = CellState.Infected;
                        local.Infected++;
                    }
                }
                else if (state == CellState.Recovered)
                {
                    next[idx] = CellState.Recovered;
                    local.Recovered++;
                }
                else
                {
                    next[idx] = CellState.Dead;
                    local.Dead++;
                }
            }
        }

        return local;
    }

    private static byte[] AssembleGlobalGrid(BlockBuffer[] buffers, int rows, int cols)
    {
        byte[] global = new byte[rows * cols];
        foreach (var buf in buffers)
        {
            var d = buf.Desc;
            for (int lr = 0; lr < d.RowCount; lr++)
                Buffer.BlockCopy(buf.Current, (lr + 1) * buf.Stride + 1, global, (d.RowStart + lr) * cols, cols);
        }
        return global;
    }

    public static void SaveHistoryCsv(string path, DailyStats[] history)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var sb = new StringBuilder();
        sb.AppendLine("day,susceptible,infected,recovered,dead,new_infections,new_recovered,new_deaths,cumulative_infected,r_effective");
        foreach (var d in history)
        {
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9:F6}\n",
                d.Day, d.Susceptible, d.Infected, d.Recovered, d.Dead,
                d.NewInfections, d.NewRecovered, d.NewDeaths,
                d.CumulativeInfected, d.EffectiveR);
        }
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }
}
