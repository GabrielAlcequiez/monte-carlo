using System.Globalization;

namespace MonteCarloSIR.Paralelo;

public static class Program
{
    public static int Main(string[] args)
    {
        int cores = GetIntArg(args, "--cores", 4);
        int rows = GetIntArg(args, "--rows", 1000);
        int cols = GetIntArg(args, "--cols", 1000);
        int days = GetIntArg(args, "--days", 365);
        double pInf = GetDoubleArg(args, "--pinf", 0.12);
        double pRec = GetDoubleArg(args, "--prec", 0.08);
        double pDie = GetDoubleArg(args, "--pdie", 0.005);
        ulong seed = GetUlongArg(args, "--seed", 20260412UL);
        string? csvOut = GetStringArg(args, "--csv", null);

        var config = new SirdConfig(rows, cols, days, pInf, pRec, pDie, seed);
        Console.WriteLine($"[PARALELO - {cores} cores] Iniciando simulación SIRD {rows}x{cols} ({(long)rows * cols:N0} personas), {days} días...");
        Console.WriteLine($"             p_inf={pInf}, p_rec={pRec}, p_die={pDie}, seed={seed}");

        var engine = new SirdParallelEngine(config);
        var result = engine.Run(cores);
        var last = result.History[^1];

        Console.WriteLine($"[PARALELO - {cores} cores] Partición: {result.BlockRows}x{result.BlockCols} bloques + ghost-cells");
        Console.WriteLine($"             Tiempo total: {result.Timings.TotalMs:F2} ms ({result.Timings.TotalMs / 1000.0:F3} s)");
        Console.WriteLine($"             Desglose promedio/hilo: Cómputo={result.Timings.ComputeMs:F2} ms | Ghost-cells={result.Timings.HaloExchangeMs:F2} ms | Sync+Reducción={result.Timings.SyncAndReduceMs:F2} ms");
        Console.WriteLine($"             Día {days}: S={last.Susceptible:N0} | I={last.Infected:N0} | R={last.Recovered:N0} | D={last.Dead:N0}");
        Console.WriteLine($"             Infectados acumulados: {last.CumulativeInfected:N0} ({100.0 * last.CumulativeInfected / ((double)rows * cols):F2}%)");
        Console.WriteLine($"             Pico de infectados: {result.PeakInfected:N0} (día {result.PeakDay})");
        Console.WriteLine($"             R0 empírico inicial: {result.EmpiricalR0:F3} (teórico campo medio: {config.TheoreticalMeanFieldR0:F3})");

        if (!string.IsNullOrWhiteSpace(csvOut))
        {
            SirdParallelEngine.SaveHistoryCsv(csvOut, result.History);
            Console.WriteLine($"             Historial guardado en: {csvOut}");
        }

        return 0;
    }

    private static int GetIntArg(string[] args, string flag, int def)
    {
        string? val = GetStringArg(args, flag, null);
        return val is not null && int.TryParse(val, CultureInfo.InvariantCulture, out int n) ? n : def;
    }

    private static double GetDoubleArg(string[] args, string flag, double def)
    {
        string? val = GetStringArg(args, flag, null);
        return val is not null && double.TryParse(val, CultureInfo.InvariantCulture, out double d) ? d : def;
    }

    private static ulong GetUlongArg(string[] args, string flag, ulong def)
    {
        string? val = GetStringArg(args, flag, null);
        return val is not null && ulong.TryParse(val, CultureInfo.InvariantCulture, out ulong u) ? u : def;
    }

    private static string? GetStringArg(string[] args, string flag, string? def)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return def;
    }
}
