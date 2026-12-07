using ScottPlot;
using Seq = MonteCarloSIR.Secuencial;

namespace MonteCarloSIR.Experimentos;

/// <summary>
/// Genera directamente las gráficas PNG de alta resolución usando ScottPlot 5:
/// 1. Strong Scaling: Speed-up observado vs. ideal + ajuste Amdahl + tiempo total (ms).
/// 2. Curvas epidemiológicas SIRD (S, I, R, D, acumulados) + número reproductivo R_t.
/// </summary>
public static class ChartGenerator
{
    public static void GenerateSpeedupPng(string pngPath, List<ScalingRow> rows)
    {
        var parRows = rows.Where(r => r.Mode == "Paralelo").OrderBy(r => r.Cores).ToList();
        double[] cores = parRows.Select(r => (double)r.Cores).ToArray();
        double[] spPar1 = parRows.Select(r => r.SpeedupVsPar1).ToArray();
        double[] spSeq = parRows.Select(r => r.SpeedupVsSeq).ToArray();
        double[] timesMs = parRows.Select(r => r.MedianTotalMs).ToArray();

        // Ajuste por Ley de Amdahl usando el punto de 8 núcleos
        double sp8 = spPar1[^1];
        double p8 = cores[^1];
        double serialFrac = Math.Clamp((1.0 / sp8 - 1.0 / p8) / (1.0 - 1.0 / p8), 0.0, 0.99);
        double parallelFrac = 1.0 - serialFrac;
        double[] amdahlX = Enumerable.Range(0, 36).Select(i => 1.0 + 7.0 * i / 35.0).ToArray();
        double[] amdahlY = amdahlX.Select(c => 1.0 / (serialFrac + parallelFrac / c)).ToArray();

        var plt = new Plot();
        plt.FigureBackground.Color = Colors.White;
        plt.DataBackground.Color = Color.FromHex("#F8FAFC");

        // Barras de tiempo total en el eje Y derecho (fondo suave)
        var bars = plt.Add.Bars(cores, timesMs);
        bars.Axes.YAxis = plt.Axes.Right;
        bars.Color = Color.FromHex("#93C5FD").WithAlpha(0.45);
        bars.LegendText = "Tiempo total (ms, eje der.)";
        foreach (var b in bars.Bars) b.Size = 0.55;

        // Líneas de Speed-up en el eje Y izquierdo
        var ideal = plt.Add.Scatter(new[] { 1.0, 8.0 }, new[] { 1.0, 8.0 });
        ideal.LegendText = "Speed-up ideal (S = P)";
        ideal.Color = Color.FromHex("#94A3B8");
        ideal.LineWidth = 2;
        ideal.LinePattern = LinePattern.Dashed;
        ideal.MarkerSize = 0;

        var amdahl = plt.Add.Scatter(amdahlX, amdahlY);
        amdahl.LegendText = $"Ley de Amdahl (f = {parallelFrac * 100:F1}%)";
        amdahl.Color = Color.FromHex("#F59E0B");
        amdahl.LineWidth = 2;
        amdahl.LinePattern = LinePattern.Dotted;
        amdahl.MarkerSize = 0;

        var obsPar1 = plt.Add.Scatter(cores, spPar1);
        obsPar1.LegendText = "Speed-up vs. 1 core paralelo (T₁/Tₚ)";
        obsPar1.Color = Color.FromHex("#2563EB");
        obsPar1.LineWidth = 3;
        obsPar1.MarkerSize = 8;

        var obsSeq = plt.Add.Scatter(cores, spSeq);
        obsSeq.LegendText = "Speed-up vs. secuencial (Tₛ/Tₚ)";
        obsSeq.Color = Color.FromHex("#10B981");
        obsSeq.LineWidth = 2.2f;
        obsSeq.MarkerSize = 6;

        // Etiquetas de valor en cada punto
        foreach (var r in parRows)
        {
            var txt = plt.Add.Text($"{r.SpeedupVsPar1:F2}x\n({r.MedianTotalMs:F0} ms)", r.Cores, r.SpeedupVsPar1 + 0.35);
            txt.LabelFontSize = 11;
            txt.LabelBold = true;
            txt.LabelFontColor = Color.FromHex("#0F172A");
            txt.LabelAlignment = Alignment.LowerCenter;
        }

        plt.Title("Strong Scaling (1,000 × 1,000 · 365 días): Speed-up y Tiempo Total");
        plt.XLabel("Número de núcleos (P)");
        plt.YLabel("Speed-up S(P)");
        plt.Axes.Right.Label.Text = "Tiempo total (ms)";
        plt.Axes.Bottom.SetTicks(cores, ["1 core\n(1×1)", "2 cores\n(2×1)", "4 cores\n(4×1)", "8 cores\n(8×1)"]);
        plt.Axes.SetLimitsX(0.3, 8.7);
        plt.Axes.SetLimitsY(0, 8.5, plt.Axes.Left);
        plt.Axes.SetLimitsY(0, Math.Ceiling(timesMs.Max() / 200.0) * 200.0 + 200.0, plt.Axes.Right);
        plt.ShowLegend(Alignment.UpperLeft);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pngPath))!);
        plt.SavePng(pngPath, 1080, 500);
    }

    public static void GenerateEpidemicCurvesPng(string pngPath, Seq.DailyStats[] history, double empiricalR0, long peakInfected, int peakDay)
    {
        double pop = history[0].Susceptible + history[0].Infected + history[0].Recovered + history[0].Dead;
        double[] days = history.Select(d => (double)d.Day).ToArray();
        double[] pctS = history.Select(d => 100.0 * d.Susceptible / pop).ToArray();
        double[] pctI = history.Select(d => 100.0 * d.Infected / pop).ToArray();
        double[] pctR = history.Select(d => 100.0 * d.Recovered / pop).ToArray();
        double[] pctD = history.Select(d => 100.0 * d.Dead / pop).ToArray();
        double[] pctCum = history.Select(d => 100.0 * d.CumulativeInfected / pop).ToArray();

        // Media móvil de 7 días para R_t (desde día 5 para lectura limpia)
        var rtDays = new List<double>();
        var rtVals = new List<double>();
        for (int i = 5; i < history.Length; i++)
        {
            int s = Math.Max(1, i - 3), e = Math.Min(history.Length - 1, i + 3);
            double avg = 0;
            for (int k = s; k <= e; k++) avg += history[k].EffectiveR;
            rtDays.Add(history[i].Day);
            rtVals.Add(Math.Min(3.5, avg / (e - s + 1)));
        }

        var plt = new Plot();
        plt.FigureBackground.Color = Colors.White;
        plt.DataBackground.Color = Color.FromHex("#F8FAFC");

        void AddCurve(double[] y, string label, string hex, float width = 2.4f, LinePattern? pattern = null)
        {
            var s = plt.Add.Scatter(days, y);
            s.LegendText = label;
            s.Color = Color.FromHex(hex);
            s.LineWidth = width;
            s.LinePattern = pattern ?? LinePattern.Solid;
            s.MarkerSize = 0;
        }

        AddCurve(pctS, "Susceptibles (S)", "#64748B");
        AddCurve(pctI, "Infectados activos (I)", "#EF4444", 3.0f);
        AddCurve(pctR, "Recuperados (R)", "#16A34A");
        AddCurve(pctD, "Fallecidos (D)", "#111827");
        AddCurve(pctCum, "Infectados acumulados", "#9333EA", 2.0f, LinePattern.Dashed);

        // R_t en el eje Y derecho
        var rtCurve = plt.Add.Scatter(rtDays.ToArray(), rtVals.ToArray());
        rtCurve.Axes.YAxis = plt.Axes.Right;
        rtCurve.LegendText = $"Rₜ media móvil 7d (R₀ = {empiricalR0:F2}, eje der.)";
        rtCurve.Color = Color.FromHex("#0284C7");
        rtCurve.LineWidth = 2.2f;
        rtCurve.MarkerSize = 0;

        var rtOne = plt.Add.HorizontalLine(1.0);
        rtOne.Axes.YAxis = plt.Axes.Right;
        rtOne.Color = Color.FromHex("#DC2626").WithAlpha(0.7);
        rtOne.LineWidth = 1.5f;
        rtOne.LinePattern = LinePattern.Dashed;

        plt.Title($"Dinámica SIRD (N = 1,000,000 · 365 días) — Pico: {peakInfected:N0} (día {peakDay}) · R₀ = {empiricalR0:F2}");
        plt.XLabel("Día de simulación");
        plt.YLabel("Porcentaje de la población (%)");
        plt.Axes.Right.Label.Text = "Número reproductivo efectivo Rₜ";
        plt.Axes.SetLimitsX(0, 365);
        plt.Axes.SetLimitsY(0, 102, plt.Axes.Left);
        plt.Axes.SetLimitsY(0, 3.6, plt.Axes.Right);
        plt.ShowLegend(Alignment.MiddleLeft);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pngPath))!);
        plt.SavePng(pngPath, 1080, 500);
    }
}
