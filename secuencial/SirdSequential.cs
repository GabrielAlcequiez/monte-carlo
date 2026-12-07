using System.Globalization;
using System.Text;

namespace MonteCarloSIR.Secuencial;

/// <summary>
/// Estados epidemiológicos del modelo SIRD.
/// </summary>
public static class CellState
{
    public const byte Susceptible = 0;
    public const byte Infected = 1;
    public const byte Recovered = 2;
    public const byte Dead = 3;
}

/// <summary>
/// Parámetros de configuración de la simulación SIRD 2-D.
/// </summary>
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
    /// <summary>
    /// R0 teórico bajo mezcla homogénea con vecindad de Moore (z = 8 vecinos).
    /// </summary>
    public double TheoreticalMeanFieldR0 => (8.0 * PInfect) / (PRecover + PDie);
}

/// <summary>
/// Estadísticas globales capturadas al final de cada día.
/// </summary>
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
/// Resultado completo de una ejecución secuencial.
/// </summary>
public sealed class SequentialRunResult
{
    public required SirdConfig Config { get; init; }
    public required byte[] FinalGrid { get; init; } // Tamaño Rows * Cols (sin borde)
    public required DailyStats[] History { get; init; } // Índice 0..Days
    public required double EmpiricalR0 { get; init; }
    public required double ElapsedMilliseconds { get; init; }
    public required long PeakInfected { get; init; }
    public required int PeakDay { get; init; }
}

/// <summary>
/// Implementación secuencial de referencia del modelo SIRD estocástico en grilla 2-D.
/// Usa doble búfer con borde fijo de 1 celda para evitar comprobaciones de límites en el bucle interno.
/// </summary>
public sealed class SirdSequentialEngine
{
    private readonly SirdConfig _config;
    private readonly double[] _infectProbByNeighbors;

    public SirdSequentialEngine(SirdConfig config)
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

    /// <summary>
    /// Crea la configuración inicial de focos deterministas (12 focos 3x3 distribuidos en la grilla grande,
    /// o un único foco central si la grilla es pequeña).
    /// </summary>
    public static byte[] CreateInitialGrid(int rows, int cols)
    {
        byte[] grid = new byte[rows * cols];

        if (rows < 100 || cols < 100)
        {
            grid[(rows / 2) * cols + (cols / 2)] = CellState.Infected;
            return grid;
        }

        // 12 focos distribuidos en la grilla 1000x1000 para generar frentes que convergen durante los 365 días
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

    /// <summary>
    /// Ejecuta la simulación secuencial completa. Opcionalmente invoca un callback con una vista
    /// de la grilla cada 'snapshotInterval' días (para visualización animada).
    /// </summary>
    public SequentialRunResult Run(
        byte[]? initialGrid = null,
        Action<int, byte[], int, int, DailyStats>? onSnapshot = null,
        int snapshotInterval = 0)
    {
        int rows = _config.Rows;
        int cols = _config.Cols;
        int stride = cols + 2;
        int totalPadded = (rows + 2) * stride;

        byte[] current = new byte[totalPadded];
        byte[] next = new byte[totalPadded];

        byte[] source = initialGrid ?? CreateInitialGrid(rows, cols);
        if (source.Length != rows * cols)
            throw new ArgumentException($"La grilla inicial debe tener {rows * cols} elementos.");

        long initS = 0, initI = 0, initR = 0, initD = 0;
        for (int r = 0; r < rows; r++)
        {
            int srcOffset = r * cols;
            int dstOffset = (r + 1) * stride + 1;
            Buffer.BlockCopy(source, srcOffset, current, dstOffset, cols);

            for (int c = 0; c < cols; c++)
            {
                switch (source[srcOffset + c])
                {
                    case CellState.Susceptible: initS++; break;
                    case CellState.Infected: initI++; break;
                    case CellState.Recovered: initR++; break;
                    case CellState.Dead: initD++; break;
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

        long peakInfected = initI;
        int peakDay = 0;

        if (onSnapshot is not null && snapshotInterval > 0)
        {
            onSnapshot(0, ExtractInterior(current, rows, cols, stride), rows, cols, history[0]);
        }

        double pDie = _config.PDie;
        double pDiePlusRec = _config.PDie + _config.PRecover;
        double removalRate = _config.PRecover + _config.PDie;
        ulong seed = _config.Seed;
        double[] infectProb = _infectProbByNeighbors;

        // Para estimar R0 empírico durante la fase inicial del brote (días 1..25 o mientras S/N >= 0.90)
        double r0Numerator = 0.0;
        double r0Denominator = 0.0;
        double totalPop = (double)rows * cols;

        var sw = System.Diagnostics.Stopwatch.StartNew();

        long prevInfected = initI;

        for (int day = 1; day <= _config.Days; day++)
        {
            long countS = 0;
            long countI = 0;
            long countR = 0;
            long countD = 0;
            long newInf = 0;
            long newRec = 0;
            long newDie = 0;

            for (int r = 1; r <= rows; r++)
            {
                int rowOffset = r * stride;
                int upOffset = rowOffset - stride;
                int downOffset = rowOffset + stride;
                int globalRow = r - 1;

                for (int c = 1; c <= cols; c++)
                {
                    int idx = rowOffset + c;
                    byte state = current[idx];

                    if (state == CellState.Susceptible)
                    {
                        int k =
                            (current[upOffset + c - 1] == CellState.Infected ? 1 : 0) +
                            (current[upOffset + c] == CellState.Infected ? 1 : 0) +
                            (current[upOffset + c + 1] == CellState.Infected ? 1 : 0) +
                            (current[idx - 1] == CellState.Infected ? 1 : 0) +
                            (current[idx + 1] == CellState.Infected ? 1 : 0) +
                            (current[downOffset + c - 1] == CellState.Infected ? 1 : 0) +
                            (current[downOffset + c] == CellState.Infected ? 1 : 0) +
                            (current[downOffset + c + 1] == CellState.Infected ? 1 : 0);

                        if (k > 0)
                        {
                            double u = FastRng.NextDouble(seed, day, globalRow, c - 1);
                            if (u < infectProb[k])
                            {
                                next[idx] = CellState.Infected;
                                countI++;
                                newInf++;
                            }
                            else
                            {
                                next[idx] = CellState.Susceptible;
                                countS++;
                            }
                        }
                        else
                        {
                            next[idx] = CellState.Susceptible;
                            countS++;
                        }
                    }
                    else if (state == CellState.Infected)
                    {
                        double u = FastRng.NextDouble(seed, day, globalRow, c - 1);
                        if (u < pDie)
                        {
                            next[idx] = CellState.Dead;
                            countD++;
                            newDie++;
                        }
                        else if (u < pDiePlusRec)
                        {
                            next[idx] = CellState.Recovered;
                            countR++;
                            newRec++;
                        }
                        else
                        {
                            next[idx] = CellState.Infected;
                            countI++;
                        }
                    }
                    else if (state == CellState.Recovered)
                    {
                        next[idx] = CellState.Recovered;
                        countR++;
                    }
                    else
                    {
                        next[idx] = CellState.Dead;
                        countD++;
                    }
                }
            }

            // Intercambio de búferes O(1)
            (current, next) = (next, current);

            cumulativeInfected += newInf;
            double effectiveR = (prevInfected > 0 && removalRate > 0.0)
                ? newInf / (prevInfected * removalRate)
                : 0.0;

            if (day <= 25 && prevInfected > 0 && (countS / totalPop) >= 0.90)
            {
                r0Numerator += newInf;
                r0Denominator += prevInfected * removalRate;
            }

            if (countI > peakInfected)
            {
                peakInfected = countI;
                peakDay = day;
            }

            var stats = new DailyStats(
                Day: day,
                Susceptible: countS,
                Infected: countI,
                Recovered: countR,
                Dead: countD,
                NewInfections: newInf,
                NewRecovered: newRec,
                NewDeaths: newDie,
                CumulativeInfected: cumulativeInfected,
                EffectiveR: effectiveR
            );
            history[day] = stats;
            prevInfected = countI;

            if (onSnapshot is not null && snapshotInterval > 0 && (day % snapshotInterval == 0 || day == _config.Days))
            {
                onSnapshot(day, ExtractInterior(current, rows, cols, stride), rows, cols, stats);
            }
        }

        sw.Stop();

        double empiricalR0 = r0Denominator > 0.0 ? r0Numerator / r0Denominator : 0.0;

        return new SequentialRunResult
        {
            Config = _config,
            FinalGrid = ExtractInterior(current, rows, cols, stride),
            History = history,
            EmpiricalR0 = empiricalR0,
            ElapsedMilliseconds = sw.Elapsed.TotalMilliseconds,
            PeakInfected = peakInfected,
            PeakDay = peakDay
        };
    }

    private static byte[] ExtractInterior(byte[] padded, int rows, int cols, int stride)
    {
        byte[] result = new byte[rows * cols];
        for (int r = 0; r < rows; r++)
        {
            Buffer.BlockCopy(padded, (r + 1) * stride + 1, result, r * cols, cols);
        }
        return result;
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
