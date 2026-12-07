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

/// <summary>
/// Desglose de tiempos promedio por trabajador para análisis de escalabilidad (Ley de Amdahl).
/// </summary>
public readonly record struct PhaseTimings(
    double TotalMs,
    double HaloExchangeMs,
    double ComputeMs,
    double SyncAndReduceMs
);

public sealed class ParallelRunResult
{
    public required SirdConfig Config { get; init; }
    public required int Cores { get; init; }
    public required int BlockRows { get; init; }
    public required int BlockCols { get; init; }
    public required byte[] FinalGrid { get; init; }
    public required DailyStats[] History { get; init; }
    public required double EmpiricalR0 { get; init; }
    public required PhaseTimings Timings { get; init; }
    public required long PeakInfected { get; init; }
    public required int PeakDay { get; init; }
}

/// <summary>
/// Búfer local de un bloque con halo explícito de 1 celda (ghost-cells) en los 4 lados y 4 esquinas.
/// Tamaño físico: (RowCount + 2) × (ColCount + 2).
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
/// Motor paralelo del modelo SIRD 2-D:
/// - Descomposición de dominio 2-D en bloques con memoria local independiente.
/// - Intercambio explícito de ghost-cells (filas, columnas y esquinas fronterizas) cada día.
/// - Hilos dedicados persistentes sincronizados mediante Barrier.
/// - Reducción paralela en árbol binario de estadísticas globales (acumulados y R0/Rt).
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
        {
            _infectProbByNeighbors[k] = 1.0 - Math.Pow(1.0 - config.PInfect, k);
        }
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
            {
                for (int dc = -1; dc <= 1; dc++)
                {
                    grid[(cr + dr) * cols + (cc + dc)] = CellState.Infected;
                }
            }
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
        if (source.Length != rows * cols)
            throw new ArgumentException($"La grilla inicial debe tener {rows * cols} elementos.");

        var (descriptors, blockRows, blockCols) = GridPartitioner.Partition(rows, cols, cores);
        int workerCount = descriptors.Length;
        var buffers = new BlockBuffer[workerCount];

        long initS = 0, initI = 0, initR = 0, initD = 0;

        // Distribuir la grilla inicial en los búferes locales de cada bloque (interior [1..RowCount, 1..ColCount])
        for (int b = 0; b < workerCount; b++)
        {
            var buf = new BlockBuffer(descriptors[b]);
            buffers[b] = buf;
            var d = descriptors[b];

            for (int lr = 0; lr < d.RowCount; lr++)
            {
                int srcOff = (d.RowStart + lr) * cols + d.ColStart;
                int dstOff = (lr + 1) * buf.Stride + 1;
                Buffer.BlockCopy(source, srcOff, buf.Current, dstOff, d.ColCount);

                for (int lc = 0; lc < d.ColCount; lc++)
                {
                    switch (source[srcOff + lc])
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
        history[0] = new DailyStats(
            Day: 0,
            Susceptible: initS,
            Infected: initI,
            Recovered: initR,
            Dead: initD,
            NewInfections: 0,
            NewRecovered: 0,
            NewDeaths: 0,
            CumulativeInfected: cumulativeInfected,
            EffectiveR: 0.0
        );

        if (onSnapshot is not null && snapshotInterval > 0)
        {
            onSnapshot(0, AssembleGlobalGrid(buffers, rows, cols), rows, cols, history[0]);
        }

        var partials = new BlockDailyPartial[workerCount];
        long[] haloTicks = new long[workerCount];
        long[] computeTicks = new long[workerCount];
        long[] syncReduceTicks = new long[workerCount];

        double pDie = _config.PDie;
        double pDiePlusRec = _config.PDie + _config.PRecover;
        double removalRate = _config.PRecover + _config.PDie;
        ulong seed = _config.Seed;
        double[] infectProb = _infectProbByNeighbors;
        double totalPop = (double)rows * cols;

        long peakInfected = initI;
        int peakDay = 0;
        long prevInfected = initI;
        double r0Numerator = 0.0;
        double r0Denominator = 0.0;

        var barrier = workerCount > 1 ? new FastBarrier(workerCount) : null;

        void WorkerLoop(int workerId)
        {
            var myBuf = buffers[workerId];
            var desc = myBuf.Desc;
            int localRows = desc.RowCount;
            int localCols = desc.ColCount;
            int stride = myBuf.Stride;
            int rowStart = desc.RowStart;
            int colStart = desc.ColStart;

            long myHaloTicks = 0;
            long myComputeTicks = 0;
            long mySyncReduceTicks = 0;

            for (int day = 1; day <= _config.Days; day++)
            {
                // =========================================================================
                // FASE 1: INTERCAMBIO DE GHOST-CELLS (HALO EXCHANGE)
                // Cada bloque llena sus 4 bordes fantasma y 4 esquinas fantasma leyendo
                // exclusivamente el interior inmutable de 'Current' de sus bloques vecinos.
                // =========================================================================
                long t0 = Stopwatch.GetTimestamp();
                ExchangeGhostCells(myBuf, buffers);
                long t1 = Stopwatch.GetTimestamp();
                myHaloTicks += (t1 - t0);

                // =========================================================================
                // FASE 2: ACTUALIZACIÓN LOCAL DEL BLOQUE Y CONTEO EN REGISTROS LOCALES
                // =========================================================================
                byte[] current = myBuf.Current;
                byte[] next = myBuf.Next;

                long localS = 0, localI = 0, localR = 0, localD = 0;
                long localNewInf = 0, localNewRec = 0, localNewDie = 0;

                for (int lr = 1; lr <= localRows; lr++)
                {
                    int rowOff = lr * stride;
                    int upOff = rowOff - stride;
                    int downOff = rowOff + stride;
                    int globalRow = rowStart + (lr - 1);

                    for (int lc = 1; lc <= localCols; lc++)
                    {
                        int idx = rowOff + lc;
                        byte state = current[idx];

                        if (state == CellState.Susceptible)
                        {
                            int k =
                                (current[upOff + lc - 1] == CellState.Infected ? 1 : 0) +
                                (current[upOff + lc] == CellState.Infected ? 1 : 0) +
                                (current[upOff + lc + 1] == CellState.Infected ? 1 : 0) +
                                (current[idx - 1] == CellState.Infected ? 1 : 0) +
                                (current[idx + 1] == CellState.Infected ? 1 : 0) +
                                (current[downOff + lc - 1] == CellState.Infected ? 1 : 0) +
                                (current[downOff + lc] == CellState.Infected ? 1 : 0) +
                                (current[downOff + lc + 1] == CellState.Infected ? 1 : 0);

                            if (k > 0)
                            {
                                double u = FastRng.NextDouble(seed, day, globalRow, colStart + (lc - 1));
                                if (u < infectProb[k])
                                {
                                    next[idx] = CellState.Infected;
                                    localI++;
                                    localNewInf++;
                                }
                                else
                                {
                                    next[idx] = CellState.Susceptible;
                                    localS++;
                                }
                            }
                            else
                            {
                                next[idx] = CellState.Susceptible;
                                localS++;
                            }
                        }
                        else if (state == CellState.Infected)
                        {
                            double u = FastRng.NextDouble(seed, day, globalRow, colStart + (lc - 1));
                            if (u < pDie)
                            {
                                next[idx] = CellState.Dead;
                                localD++;
                                localNewDie++;
                            }
                            else if (u < pDiePlusRec)
                            {
                                next[idx] = CellState.Recovered;
                                localR++;
                                localNewRec++;
                            }
                            else
                            {
                                next[idx] = CellState.Infected;
                                localI++;
                            }
                        }
                        else if (state == CellState.Recovered)
                        {
                            next[idx] = CellState.Recovered;
                            localR++;
                        }
                        else
                        {
                            next[idx] = CellState.Dead;
                            localD++;
                        }
                    }
                }

                // Escribir acumulador parcial en el slot privado alineado a caché
                partials[workerId].Susceptible = localS;
                partials[workerId].Infected = localI;
                partials[workerId].Recovered = localR;
                partials[workerId].Dead = localD;
                partials[workerId].NewInfections = localNewInf;
                partials[workerId].NewRecovered = localNewRec;
                partials[workerId].NewDeaths = localNewDie;

                long t2 = Stopwatch.GetTimestamp();
                myComputeTicks += (t2 - t1);

                // =========================================================================
                // FASE 3: BARRERA + INTERCAMBIO DE BÚFERES + REDUCCIÓN PARALELA EN ÁRBOL
                // =========================================================================
                // Barrera 1: garantiza que TODOS terminaron de leer 'Current' (Fase 1 y 2)
                // y escribieron sus acumulados parciales antes de intercambiar búferes y reducir.
                barrier?.SignalAndWait();

                // Intercambio O(1) de referencias locales (seguro porque nadie lee 'Current' ahora)
                myBuf.Swap();

                // Reducción paralela en árbol binario O(log2 P)
                ParallelReducer.TreeReduce(partials, workerId, workerCount, barrier);

                // Solo el hilo 0 registra las estadísticas globales reducidas (acumulados y R_t / R0)
                if (workerId == 0)
                {
                    ref readonly var total = ref partials[0];
                    cumulativeInfected += total.NewInfections;

                    double effectiveR = (prevInfected > 0 && removalRate > 0.0)
                        ? total.NewInfections / (prevInfected * removalRate)
                        : 0.0;

                    if (day <= 25 && prevInfected > 0 && (total.Susceptible / totalPop) >= 0.90)
                    {
                        r0Numerator += total.NewInfections;
                        r0Denominator += prevInfected * removalRate;
                    }

                    if (total.Infected > peakInfected)
                    {
                        peakInfected = total.Infected;
                        peakDay = day;
                    }

                    var stats = new DailyStats(
                        Day: day,
                        Susceptible: total.Susceptible,
                        Infected: total.Infected,
                        Recovered: total.Recovered,
                        Dead: total.Dead,
                        NewInfections: total.NewInfections,
                        NewRecovered: total.NewRecovered,
                        NewDeaths: total.NewDeaths,
                        CumulativeInfected: cumulativeInfected,
                        EffectiveR: effectiveR
                    );
                    history[day] = stats;
                    prevInfected = total.Infected;

                    if (onSnapshot is not null && snapshotInterval > 0 && (day % snapshotInterval == 0 || day == _config.Days))
                    {
                        onSnapshot(day, AssembleGlobalGrid(buffers, rows, cols), rows, cols, stats);
                    }
                }

                // Si hubo snapshot en este día, esperar a que hilo 0 termine de leer los buffers antes de iniciar el día siguiente
                if (onSnapshot is not null && snapshotInterval > 0 && (day % snapshotInterval == 0 || day == _config.Days))
                {
                    barrier?.SignalAndWait();
                }

                long t3 = Stopwatch.GetTimestamp();
                mySyncReduceTicks += (t3 - t2);
            }

            haloTicks[workerId] = myHaloTicks;
            computeTicks[workerId] = myComputeTicks;
            syncReduceTicks[workerId] = mySyncReduceTicks;
        }

        var sw = Stopwatch.StartNew();

        if (workerCount == 1)
        {
            WorkerLoop(0);
        }
        else
        {
            var threads = new Thread[workerCount - 1];
            for (int w = 1; w < workerCount; w++)
            {
                int id = w;
                threads[w - 1] = new Thread(() => WorkerLoop(id))
                {
                    IsBackground = true,
                    Name = $"SirdWorker-{id}"
                };
                threads[w - 1].Start();
            }

            // El hilo principal actúa como trabajador 0
            WorkerLoop(0);

            for (int i = 0; i < threads.Length; i++)
            {
                threads[i].Join();
            }
        }

        sw.Stop();

        double ticksToMs = 1000.0 / Stopwatch.Frequency;
        double avgHaloMs = haloTicks.Average() * ticksToMs;
        double avgComputeMs = computeTicks.Average() * ticksToMs;
        double avgSyncReduceMs = syncReduceTicks.Average() * ticksToMs;

        double empiricalR0 = r0Denominator > 0.0 ? r0Numerator / r0Denominator : 0.0;

        return new ParallelRunResult
        {
            Config = _config,
            Cores = workerCount,
            BlockRows = blockRows,
            BlockCols = blockCols,
            FinalGrid = AssembleGlobalGrid(buffers, rows, cols),
            History = history,
            EmpiricalR0 = empiricalR0,
            Timings = new PhaseTimings(
                TotalMs: sw.Elapsed.TotalMilliseconds,
                HaloExchangeMs: avgHaloMs,
                ComputeMs: avgComputeMs,
                SyncAndReduceMs: avgSyncReduceMs
            ),
            PeakInfected = peakInfected,
            PeakDay = peakDay
        };
    }

    /// <summary>
    /// Copia las filas, columnas y esquinas fronterizas de los bloques vecinos hacia
    /// las ghost-cells del bloque actual.
    /// </summary>
    private static void ExchangeGhostCells(BlockBuffer myBuf, BlockBuffer[] all)
    {
        var d = myBuf.Desc;
        int lr = d.RowCount;
        int lc = d.ColCount;
        int s = myBuf.Stride;
        byte[] dst = myBuf.Current;

        // 1. Borde Norte (fila fantasma 0 <- última fila interior del vecino Norte)
        if (d.NorthId >= 0)
        {
            var nb = all[d.NorthId];
            int srcOff = nb.Desc.RowCount * nb.Stride + 1;
            Buffer.BlockCopy(nb.Current, srcOff, dst, 1, lc);
        }

        // 2. Borde Sur (fila fantasma lr+1 <- primera fila interior del vecino Sur)
        if (d.SouthId >= 0)
        {
            var nb = all[d.SouthId];
            int srcOff = 1 * nb.Stride + 1;
            Buffer.BlockCopy(nb.Current, srcOff, dst, (lr + 1) * s + 1, lc);
        }

        // 3. Borde Oeste (columna fantasma 0 <- última columna interior del vecino Oeste)
        if (d.WestId >= 0)
        {
            var nb = all[d.WestId];
            byte[] src = nb.Current;
            int nbStride = nb.Stride;
            int nbLastCol = nb.Desc.ColCount;
            for (int r = 1; r <= lr; r++)
            {
                dst[r * s] = src[r * nbStride + nbLastCol];
            }
        }

        // 4. Borde Este (columna fantasma lc+1 <- primera columna interior del vecino Este)
        if (d.EastId >= 0)
        {
            var nb = all[d.EastId];
            byte[] src = nb.Current;
            int nbStride = nb.Stride;
            for (int r = 1; r <= lr; r++)
            {
                dst[r * s + lc + 1] = src[r * nbStride + 1];
            }
        }

        // 5. Las 4 esquinas fantasma (necesarias para vecindad de Moore de 8 vecinos)
        if (d.NorthWestId >= 0)
        {
            var nb = all[d.NorthWestId];
            dst[0] = nb.Current[nb.Desc.RowCount * nb.Stride + nb.Desc.ColCount];
        }
        if (d.NorthEastId >= 0)
        {
            var nb = all[d.NorthEastId];
            dst[lc + 1] = nb.Current[nb.Desc.RowCount * nb.Stride + 1];
        }
        if (d.SouthWestId >= 0)
        {
            var nb = all[d.SouthWestId];
            dst[(lr + 1) * s] = nb.Current[1 * nb.Stride + nb.Desc.ColCount];
        }
        if (d.SouthEastId >= 0)
        {
            var nb = all[d.SouthEastId];
            dst[(lr + 1) * s + lc + 1] = nb.Current[1 * nb.Stride + 1];
        }
    }

    private static byte[] AssembleGlobalGrid(BlockBuffer[] buffers, int rows, int cols)
    {
        byte[] global = new byte[rows * cols];
        foreach (var buf in buffers)
        {
            var d = buf.Desc;
            for (int lr = 0; lr < d.RowCount; lr++)
            {
                int srcOff = (lr + 1) * buf.Stride + 1;
                int dstOff = (d.RowStart + lr) * cols + d.ColStart;
                Buffer.BlockCopy(buf.Current, srcOff, global, dstOff, d.ColCount);
            }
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
