using Seq = MonteCarloSIR.Secuencial;
using Par = MonteCarloSIR.Paralelo;

namespace MonteCarloSIR.Experimentos;

public static class Program
{
    public static int Main(string[] args)
    {
        string rootDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        if (!Directory.Exists(Path.Combine(rootDir, "secuencial")))
            rootDir = Directory.GetCurrentDirectory();

        string resultsDir = Path.Combine(rootDir, "resultados");
        Directory.CreateDirectory(resultsDir);

        Console.WriteLine("======================================================================");
        Console.WriteLine("  SUITE EXPERIMENTAL: SIMULACIÓN MONTE-CARLO SIRD 2-D PARALELA (.NET)");
        Console.WriteLine("======================================================================");
        Console.WriteLine($"Directorio de resultados: {resultsDir}");
        Console.WriteLine($"Procesadores lógicos disponibles: {Environment.ProcessorCount}\n");

        // 1. Validación secuencial en casos pequeños
        if (!Seq.ValidationTests.RunAll())
        {
            Console.Error.WriteLine("ERROR: Falló la validación secuencial.");
            return 1;
        }

        // 2. Strong scaling (1, 2, 4, 8 núcleos) + verificación exacta vs secuencial
        var (scalingRows, seqRef, par8Ref) = ScalingBenchmark.RunStrongScaling(
            rows: 1000, cols: 1000, days: 365,
            pInf: 0.12, pRec: 0.08, pDie: 0.005,
            seed: 20260412UL, repeats: 3);

        if (scalingRows.Any(r => r.GridDiffCells != 0 || !r.StatsExactMatch))
        {
            Console.Error.WriteLine("ERROR: Se detectaron diferencias entre secuencial y paralelo.");
            return 2;
        }

        // 3. Exportar CSVs
        ScalingBenchmark.SaveScalingCsv(Path.Combine(resultsDir, "strong_scaling.csv"), scalingRows);
        Seq.SirdSequentialEngine.SaveHistoryCsv(Path.Combine(resultsDir, "estadisticas_diarias_seq.csv"), seqRef.History);
        Par.SirdParallelEngine.SaveHistoryCsv(Path.Combine(resultsDir, "estadisticas_diarias_par.csv"), par8Ref.History);
        Console.WriteLine("CSVs generados en resultados/.\n");

        // 4. Generar gráficas PNG directamente con ScottPlot
        ChartGenerator.GenerateSpeedupPng(Path.Combine(resultsDir, "grafica_speedup.png"), scalingRows);
        ChartGenerator.GenerateEpidemicCurvesPng(
            Path.Combine(resultsDir, "grafica_curvas_sird.png"),
            seqRef.History, seqRef.EmpiricalR0, seqRef.PeakInfected, seqRef.PeakDay);
        Console.WriteLine("Gráficas PNG generadas directamente con ScottPlot en resultados/.\n");

        // 5. Generar animación GIF side-by-side + fotograma clave PNG con ImageSharp
        GifSideBySideGenerator.Generate(
            gifPath: Path.Combine(resultsDir, "brote_side_by_side.gif"),
            previewPngPath: Path.Combine(resultsDir, "preview_side_by_side_pico.png"),
            rows: 1000, cols: 1000, days: 365,
            pInf: 0.12, pRec: 0.08, pDie: 0.005,
            seed: 20260412UL, snapshotInterval: 3);

        Console.WriteLine("=== SUITE EXPERIMENTAL COMPLETADA CON ÉXITO ===");
        return 0;
    }
}
