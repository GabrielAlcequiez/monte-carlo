using System.Globalization;
using System.Text;
using Seq = MonteCarloSIR.Secuencial;
using Par = MonteCarloSIR.Paralelo;

namespace MonteCarloSIR.Experimentos;

public sealed record ScalingRow(
    string Mode,
    int Cores,
    string Partition,
    double MedianTotalMs,
    double MeanTotalMs,
    double MinTotalMs,
    double ComputeMs,
    double HaloMs,
    double ReduceMs,
    double SpeedupVsPar1,
    double SpeedupVsSeq,
    double EfficiencyPct,
    int GridDiffCells,
    bool StatsExactMatch
);

public static class ScalingBenchmark
{
    public static (List<ScalingRow> Rows, Seq.SequentialRunResult SeqRef, Par.ParallelRunResult Par8Ref) RunStrongScaling(
        int rows = 1000,
        int cols = 1000,
        int days = 365,
        double pInf = 0.12,
        double pRec = 0.08,
        double pDie = 0.005,
        ulong seed = 20260412UL,
        int repeats = 3)
    {
        var seqCfg = new Seq.SirdConfig(rows, cols, days, pInf, pRec, pDie, seed);
        var parCfg = new Par.SirdConfig(rows, cols, days, pInf, pRec, pDie, seed);

        var seqEngine = new Seq.SirdSequentialEngine(seqCfg);
        var parEngine = new Par.SirdParallelEngine(parCfg);

        Console.WriteLine("=== WARM-UP DEL JIT (.NET 10) ===");
        new Seq.SirdSequentialEngine(new Seq.SirdConfig(200, 200, 30, pInf, pRec, pDie, seed)).Run();
        new Par.SirdParallelEngine(new Par.SirdConfig(200, 200, 30, pInf, pRec, pDie, seed)).Run(4);
        Console.WriteLine("Warm-up completado.\n");

        Console.WriteLine($"=== STRONG SCALING ({rows}x{cols} = {(long)rows * cols:N0} personas, {days} días, {repeats} repeticiones) ===");

        // 1. Medición secuencial
        var seqTimes = new List<double>();
        Seq.SequentialRunResult? seqRef = null;
        for (int r = 0; r < repeats; r++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var res = seqEngine.Run();
            seqTimes.Add(res.ElapsedMilliseconds);
            seqRef = res;
            Console.WriteLine($"  [Secuencial]      Corrida {r + 1}/{repeats}: {res.ElapsedMilliseconds:F2} ms");
        }

        double seqMedian = Median(seqTimes);

        // 2. Mediciones paralelas para 1, 2, 4, 8 núcleos
        int[] coreCounts = [1, 2, 4, 8];
        var rawParallel = new List<(int Cores, string Part, double Median, double Mean, double Min, double Comp, double Halo, double Red, int Diff, bool StatsOk)>();
        Par.ParallelRunResult? par8Ref = null;

        foreach (int cores in coreCounts)
        {
            var totTimes = new List<double>();
            var compTimes = new List<double>();
            var haloTimes = new List<double>();
            var redTimes = new List<double>();
            Par.ParallelRunResult? lastRes = null;

            for (int r = 0; r < repeats; r++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                var res = parEngine.Run(cores);
                totTimes.Add(res.Timings.TotalMs);
                compTimes.Add(res.Timings.ComputeMs);
                haloTimes.Add(res.Timings.HaloExchangeMs);
                redTimes.Add(res.Timings.ReduceMs);
                lastRes = res;
                Console.WriteLine($"  [Paralelo {cores} core] Corrida {r + 1}/{repeats}: {res.Timings.TotalMs:F2} ms (Comp={res.Timings.ComputeMs:F1}, Halo={res.Timings.HaloExchangeMs:F1}, Red={res.Timings.ReduceMs:F1})");
            }

            int diffCells = CountGridDifferences(seqRef!.FinalGrid, lastRes!.FinalGrid);
            bool statsOk = VerifyDailyStatsMatch(seqRef.History, lastRes.History);
            Console.WriteLine($"    -> Verificación vs Secuencial: diff_celdas={diffCells}, stats_exactas={statsOk}");

            rawParallel.Add((
                Cores: cores,
                Part: $"{lastRes.BlockCount}x1",
                Median: Median(totTimes),
                Mean: totTimes.Average(),
                Min: totTimes.Min(),
                Comp: Median(compTimes),
                Halo: Median(haloTimes),
                Red: Median(redTimes),
                Diff: diffCells,
                StatsOk: statsOk
            ));

            if (cores == 8) par8Ref = lastRes;
        }

        double par1Median = rawParallel[0].Median;
        var results = new List<ScalingRow>
        {
            new("Secuencial", 1, "1x1", seqMedian, seqTimes.Average(), seqTimes.Min(),
                seqMedian, 0.0, 0.0, par1Median / seqMedian, 1.0, 100.0, 0, true)
        };

        foreach (var item in rawParallel)
        {
            double spPar1 = par1Median / item.Median;
            double spSeq = seqMedian / item.Median;
            double eff = (spPar1 / item.Cores) * 100.0;

            results.Add(new ScalingRow(
                "Paralelo", item.Cores, item.Part, item.Median, item.Mean, item.Min,
                item.Comp, item.Halo, item.Red, spPar1, spSeq, eff, item.Diff, item.StatsOk));
        }

        Console.WriteLine("\n=== RESUMEN STRONG SCALING (MEDIANA) ===");
        Console.WriteLine("Modo       | Cores | Bloques | Mediana (ms) | Speed-up (T1/Tp) | Speed-up (Tseq/Tp) | Eficiencia | Diff");
        Console.WriteLine("-----------+-------+---------+--------------+------------------+--------------------+------------+-----");
        foreach (var row in results)
        {
            Console.WriteLine(
                $"{row.Mode,-10} | {row.Cores,5} | {row.Partition,7} | {row.MedianTotalMs,12:F2} | {row.SpeedupVsPar1,15:F2}x | {row.SpeedupVsSeq,17:F2}x | {row.EfficiencyPct,9:F1}% | {row.GridDiffCells,4}");
        }
        Console.WriteLine();

        return (results, seqRef!, par8Ref!);
    }

    public static void SaveScalingCsv(string path, List<ScalingRow> rows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var sb = new StringBuilder();
        sb.AppendLine("mode,cores,partition,median_ms,mean_ms,min_ms,compute_ms,halo_ms,reduce_ms,speedup_vs_par1,speedup_vs_seq,efficiency_pct,grid_diff_cells,stats_exact_match");
        foreach (var r in rows)
        {
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "{0},{1},{2},{3:F3},{4:F3},{5:F3},{6:F3},{7:F3},{8:F3},{9:F4},{10:F4},{11:F2},{12},{13}\n",
                r.Mode, r.Cores, r.Partition, r.MedianTotalMs, r.MeanTotalMs, r.MinTotalMs,
                r.ComputeMs, r.HaloMs, r.ReduceMs, r.SpeedupVsPar1, r.SpeedupVsSeq,
                r.EfficiencyPct, r.GridDiffCells, r.StatsExactMatch);
        }
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static int CountGridDifferences(byte[] a, byte[] b)
    {
        int diff = 0;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) diff++;
        return diff;
    }

    private static bool VerifyDailyStatsMatch(Seq.DailyStats[] seq, Par.DailyStats[] par)
    {
        if (seq.Length != par.Length) return false;
        for (int i = 0; i < seq.Length; i++)
        {
            if (seq[i].Susceptible != par[i].Susceptible ||
                seq[i].Infected != par[i].Infected ||
                seq[i].Recovered != par[i].Recovered ||
                seq[i].Dead != par[i].Dead ||
                seq[i].CumulativeInfected != par[i].CumulativeInfected ||
                Math.Abs(seq[i].EffectiveR - par[i].EffectiveR) > 1e-9)
                return false;
        }
        return true;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        int n = sorted.Length;
        return (n % 2 == 1) ? sorted[n / 2] : 0.5 * (sorted[n / 2 - 1] + sorted[n / 2]);
    }
}
