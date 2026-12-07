using Seq = MonteCarloSIR.Secuencial;
using Par = MonteCarloSIR.Paralelo;

namespace MonteCarloSIR.Experimentos;

public static class Program
{
    public static int Main(string[] args)
    {
        string rootDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        if (!Directory.Exists(Path.Combine(rootDir, "secuencial")))
        {
            rootDir = Directory.GetCurrentDirectory();
        }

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
            rows: 1000,
            cols: 1000,
            days: 365,
            pInf: 0.12,
            pRec: 0.08,
            pDie: 0.005,
            seed: 20260412UL,
            repeats: 3);

        // Verificar que todas las configuraciones paralelas tengan 0 diferencias
        if (scalingRows.Any(r => r.GridDiffCells != 0 || !r.StatsExactMatch))
        {
            Console.Error.WriteLine("ERROR: Se detectaron diferencias entre secuencial y paralelo.");
            return 2;
        }

        // 3. Exportar CSVs
        string scalingCsv = Path.Combine(resultsDir, "strong_scaling.csv");
        string seqDailyCsv = Path.Combine(resultsDir, "estadisticas_diarias_seq.csv");
        string parDailyCsv = Path.Combine(resultsDir, "estadisticas_diarias_par.csv");

        ScalingBenchmark.SaveScalingCsv(scalingCsv, scalingRows);
        Seq.SirdSequentialEngine.SaveHistoryCsv(seqDailyCsv, seqRef.History);
        Par.SirdParallelEngine.SaveHistoryCsv(parDailyCsv, par8Ref.History);

        Console.WriteLine($"CSVs generados:\n  - {scalingCsv}\n  - {seqDailyCsv}\n  - {parDailyCsv}\n");

        // 4. Generar gráficas vectoriales SVG (luego convertidas a PNG de alta resolución)
        string speedupSvg = Path.Combine(resultsDir, "grafica_speedup.svg");
        string curvesSvg = Path.Combine(resultsDir, "grafica_curvas_sird.svg");

        ChartGenerator.GenerateSpeedupSvg(speedupSvg, scalingRows);
        ChartGenerator.GenerateEpidemicCurvesSvg(curvesSvg, seqRef.History, seqRef.EmpiricalR0, seqRef.PeakInfected, seqRef.PeakDay);
        Console.WriteLine($"Gráficas SVG generadas:\n  - {speedupSvg}\n  - {curvesSvg}\n");

        // 5. Generar animación GIF side-by-side + fotograma clave PNG
        string gifPath = Path.Combine(resultsDir, "brote_side_by_side.gif");
        string previewPng = Path.Combine(resultsDir, "preview_side_by_side_pico.png");

        GifSideBySideGenerator.Generate(
            gifPath: gifPath,
            previewPngPath: previewPng,
            rows: 1000,
            cols: 1000,
            days: 365,
            pInf: 0.12,
            pRec: 0.08,
            pDie: 0.005,
            seed: 20260412UL,
            snapshotInterval: 3);

        Console.WriteLine("=== SUITE EXPERIMENTAL COMPLETADA CON ÉXITO ===");
        return 0;
    }
}
