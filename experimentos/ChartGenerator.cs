using System.Globalization;
using System.Text;
using Seq = MonteCarloSIR.Secuencial;

namespace MonteCarloSIR.Experimentos;

/// <summary>
/// Genera gráficas vectoriales SVG de alta calidad (listas para rasterizar a PNG y embeber en el informe PDF):
/// 1. Gráfica de Strong Scaling: Speed-up observado vs. ideal + desglose de tiempos por fase.
/// 2. Gráfica de Curvas SIRD: evolución de S, I, R, D, infectados acumulados y R_t durante 365 días.
/// </summary>
public static class ChartGenerator
{
    public static void GenerateSpeedupSvg(string svgPath, List<ScalingRow> rows)
    {
        var parRows = rows.Where(r => r.Mode == "Paralelo").OrderBy(r => r.Cores).ToList();
        var seqRow = rows.First(r => r.Mode == "Secuencial");

        int width = 1120;
        int height = 470;
        var sb = new StringBuilder();
        sb.AppendLine($"""<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}">""");
        sb.AppendLine("""
          <defs>
            <style>
              .bg { fill: #ffffff; }
              .panel { fill: #f8fafc; stroke: #cbd5e1; stroke-width: 1.2; rx: 10; }
              .title { font-family: 'Segoe UI', Arial, sans-serif; font-size: 17px; font-weight: 700; fill: #0f172a; }
              .subtitle { font-family: 'Segoe UI', Arial, sans-serif; font-size: 12px; fill: #475569; }
              .axis-label { font-family: 'Segoe UI', Arial, sans-serif; font-size: 12px; font-weight: 600; fill: #334155; }
              .tick { font-family: 'Segoe UI', Arial, sans-serif; font-size: 11px; fill: #475569; }
              .val { font-family: 'Segoe UI', Arial, sans-serif; font-size: 11.5px; font-weight: 700; fill: #0f172a; }
              .legend { font-family: 'Segoe UI', Arial, sans-serif; font-size: 11.5px; fill: #1e293b; }
              .grid { stroke: #e2e8f0; stroke-width: 1; }
              .axis { stroke: #64748b; stroke-width: 1.4; }
            </style>
          </defs>
          <rect class="bg" x="0" y="0" width="1120" height="470"/>
        """);

        // =================== PANEL IZQUIERDO: SPEED-UP ===================
        int lx = 20, ly = 18, lw = 525, lh = 434;
        sb.AppendLine($"""  <rect class="panel" x="{lx}" y="{ly}" width="{lw}" height="{lh}"/>""");
        sb.AppendLine($"""  <text class="title" x="{lx + 20}" y="{ly + 32}">Strong Scaling: Speed-up Observado vs. Ideal</text>""");
        sb.AppendLine($"""  <text class="subtitle" x="{lx + 20}" y="{ly + 50}">Grilla 1,000 × 1,000 (1M personas) · 365 días · Mediana de 3 corridas</text>""");

        double px0 = lx + 62, py0 = ly + 74, pw = 435, ph = 282;
        double maxCore = 8.0;
        double maxSpeedup = 8.5;

        double MapX(double core) => px0 + ((core - 1.0) / (maxCore - 1.0)) * pw;
        double MapY(double sp) => py0 + ph - (sp / maxSpeedup) * ph;

        // Gridlines horizontales
        for (int s = 0; s <= 8; s++)
        {
            double gy = MapY(s);
            sb.AppendLine(F($"""  <line class="grid" x1="{px0}" y1="{gy}" x2="{px0 + pw}" y2="{gy}"/>"""));
            sb.AppendLine(F($"""  <text class="tick" x="{px0 - 10}" y="{gy + 4}" text-anchor="end">{s}x</text>"""));
        }

        // Gridlines verticales para 1, 2, 4, 8
        foreach (int c in new[] { 1, 2, 4, 8 })
        {
            double gx = MapX(c);
            sb.AppendLine(F($"""  <line class="grid" x1="{gx}" y1="{py0}" x2="{gx}" y2="{py0 + ph}"/>"""));
            sb.AppendLine(F($"""  <text class="tick" x="{gx}" y="{py0 + ph + 18}" text-anchor="middle">{c} core{(c > 1 ? "s" : "")}</text>"""));
        }

        // Ejes
        sb.AppendLine(F($"""  <line class="axis" x1="{px0}" y1="{py0}" x2="{px0}" y2="{py0 + ph}"/>"""));
        sb.AppendLine(F($"""  <line class="axis" x1="{px0}" y1="{py0 + ph}" x2="{px0 + pw}" y2="{py0 + ph}"/>"""));
        sb.AppendLine(F($"""  <text class="axis-label" x="{px0 + pw / 2}" y="{py0 + ph + 40}" text-anchor="middle">Número de núcleos (P)</text>"""));
        sb.AppendLine(F($"""  <text class="axis-label" x="{lx + 20}" y="{py0 + ph / 2}" text-anchor="middle" transform="rotate(-90 {lx + 20} {py0 + ph / 2})">Speed-up S(P) = T₁ / Tₚ</text>"""));

        // Línea ideal S(p) = p
        sb.AppendLine(F($"""  <line x1="{MapX(1)}" y1="{MapY(1)}" x2="{MapX(8)}" y2="{MapY(8)}" stroke="#94a3b8" stroke-width="2" stroke-dasharray="6,5"/>"""));

        // Estimar fracción paralela efectiva f con Amdahl a partir del último punto (P=8)
        double sp8 = parRows.Last().SpeedupVsPar1;
        double p8 = parRows.Last().Cores;
        double serialFrac = Math.Clamp((1.0 / sp8 - 1.0 / p8) / (1.0 - 1.0 / p8), 0.0, 0.99);
        double parallelFrac = 1.0 - serialFrac;
        var amdahlPts = new StringBuilder();
        for (int i = 0; i <= 35; i++)
        {
            double c = 1.0 + 7.0 * i / 35.0;
            double sAmd = 1.0 / (serialFrac + parallelFrac / c);
            amdahlPts.AppendFormat(CultureInfo.InvariantCulture, "{0:F1},{1:F1} ", MapX(c), MapY(sAmd));
        }
        sb.AppendLine($"""  <polyline fill="none" stroke="#f59e0b" stroke-width="2" stroke-dasharray="3,3" points="{amdahlPts.ToString().Trim()}"/>""");

        // Curva observada (T1_par / Tp)
        var obsPts = string.Join(" ", parRows.Select(r => F($"{MapX(r.Cores)},{MapY(r.SpeedupVsPar1)}")));
        sb.AppendLine($"""  <polyline fill="none" stroke="#2563eb" stroke-width="3" points="{obsPts}"/>""");

        // Curva vs Secuencial (T_seq / Tp)
        var seqPts = string.Join(" ", parRows.Select(r => F($"{MapX(r.Cores)},{MapY(r.SpeedupVsSeq)}")));
        sb.AppendLine($"""  <polyline fill="none" stroke="#10b981" stroke-width="2.2" points="{seqPts}"/>""");

        // Puntos y etiquetas
        foreach (var r in parRows)
        {
            double cx = MapX(r.Cores);
            double cy = MapY(r.SpeedupVsPar1);
            sb.AppendLine(F($"""  <circle cx="{cx}" cy="{cy}" r="5.5" fill="#2563eb" stroke="#ffffff" stroke-width="2"/>"""));
            sb.AppendLine(F($"""  <text class="val" x="{cx}" y="{cy - 11}" text-anchor="middle">{r.SpeedupVsPar1:F2}x</text>"""));
        }

        // Leyenda izquierda
        int legX = (int)px0 + 14, legY = (int)py0 + 12;
        sb.AppendLine($"""  <rect x="{legX}" y="{legY}" width="228" height="84" rx="6" fill="#ffffff" fill-opacity="0.92" stroke="#cbd5e1"/>""");
        sb.AppendLine($"""  <line x1="{legX + 10}" y1="{legY + 18}" x2="{legX + 34}" y2="{legY + 18}" stroke="#94a3b8" stroke-width="2" stroke-dasharray="6,4"/>""");
        sb.AppendLine($"""  <text class="legend" x="{legX + 42}" y="{legY + 22}">Speed-up ideal (S = P)</text>""");
        sb.AppendLine($"""  <line x1="{legX + 10}" y1="{legY + 38}" x2="{legX + 34}" y2="{legY + 38}" stroke="#2563eb" stroke-width="3"/>""");
        sb.AppendLine($"""  <text class="legend" x="{legX + 42}" y="{legY + 42}">Observado vs. 1 core par (T₁/Tₚ)</text>""");
        sb.AppendLine($"""  <line x1="{legX + 10}" y1="{legY + 56}" x2="{legX + 34}" y2="{legY + 56}" stroke="#10b981" stroke-width="2.2"/>""");
        sb.AppendLine($"""  <text class="legend" x="{legX + 42}" y="{legY + 60}">Observado vs. secuencial (Tₛ/Tₚ)</text>""");
        sb.AppendLine($"""  <line x1="{legX + 10}" y1="{legY + 74}" x2="{legX + 34}" y2="{legY + 74}" stroke="#f59e0b" stroke-width="2" stroke-dasharray="3,3"/>""");
        sb.AppendLine(F($"""  <text class="legend" x="{legX + 42}" y="{legY + 78}">Ajuste Amdahl (f = {parallelFrac * 100:F1}%)</text>"""));

        // =================== PANEL DERECHO: TIEMPO TOTAL Y DESGLOSE ===================
        int rx = 565, ry = 18, rw = 535, rh = 434;
        sb.AppendLine($"""  <rect class="panel" x="{rx}" y="{ry}" width="{rw}" height="{rh}"/>""");
        sb.AppendLine($"""  <text class="title" x="{rx + 20}" y="{ry + 32}">Tiempo Total y Desglose por Fase (ms)</text>""");
        sb.AppendLine($"""  <text class="subtitle" x="{rx + 20}" y="{ry + 50}">Cómputo local vs. Ghost-cells vs. Sincronización/Reducción (+ Eficiencia)</text>""");

        double bx0 = rx + 68, by0 = ry + 78, bw = 440, bh = 278;
        double maxMs = Math.Ceiling(Math.Max(seqRow.MedianTotalMs, parRows.Max(r => r.MedianTotalMs)) / 200.0) * 200.0;
        if (maxMs < 400) maxMs = 400;

        double MapBarY(double ms) => by0 + bh - (ms / maxMs) * bh;

        int yTicks = 5;
        for (int i = 0; i <= yTicks; i++)
        {
            double msVal = maxMs * i / yTicks;
            double gy = MapBarY(msVal);
            sb.AppendLine(F($"""  <line class="grid" x1="{bx0}" y1="{gy}" x2="{bx0 + bw}" y2="{gy}"/>"""));
            sb.AppendLine(F($"""  <text class="tick" x="{bx0 - 10}" y="{gy + 4}" text-anchor="end">{msVal:F0}</text>"""));
        }

        sb.AppendLine(F($"""  <line class="axis" x1="{bx0}" y1="{by0}" x2="{bx0}" y2="{by0 + bh}"/>"""));
        sb.AppendLine(F($"""  <line class="axis" x1="{bx0}" y1="{by0 + bh}" x2="{bx0 + bw}" y2="{by0 + bh}"/>"""));
        sb.AppendLine(F($"""  <text class="axis-label" x="{rx + 20}" y="{by0 + bh / 2}" text-anchor="middle" transform="rotate(-90 {rx + 20} {by0 + bh / 2})">Tiempo de ejecución (ms)</text>"""));
        sb.AppendLine(F($"""  <text class="axis-label" x="{bx0 + bw / 2}" y="{by0 + bh + 42}" text-anchor="middle">Configuración de ejecución</text>"""));

        var barItems = new List<(string Label, string Sub, ScalingRow Row)>
        {
            ("Seq", "1×1", seqRow),
            ("Par 1", "1×1", parRows[0]),
            ("Par 2", "2×1", parRows[1]),
            ("Par 4", "2×2", parRows[2]),
            ("Par 8", "4×2", parRows[3]),
        };

        double slotW = bw / barItems.Count;
        double barW = slotW * 0.56;

        for (int i = 0; i < barItems.Count; i++)
        {
            var (label, sub, r) = barItems[i];
            double centerX = bx0 + slotW * (i + 0.5);
            double x = centerX - barW / 2.0;

            double compMs = r.Mode == "Secuencial" ? r.MedianTotalMs : Math.Min(r.ComputeMs, r.MedianTotalMs);
            double haloMs = r.Mode == "Secuencial" ? 0.0 : r.HaloMs;
            double syncMs = r.Mode == "Secuencial" ? 0.0 : Math.Max(0.0, r.MedianTotalMs - compMs - haloMs);

            double hComp = (compMs / maxMs) * bh;
            double hHalo = (haloMs / maxMs) * bh;
            double hSync = (syncMs / maxMs) * bh;

            double yComp = by0 + bh - hComp;
            double yHalo = yComp - hHalo;
            double ySync = yHalo - hSync;

            string compFill = r.Mode == "Secuencial" ? "#64748b" : "#3b82f6";
            sb.AppendLine(F($"""  <rect x="{x}" y="{yComp}" width="{barW}" height="{hComp}" fill="{compFill}"/>"""));
            if (hHalo > 0.3)
                sb.AppendLine(F($"""  <rect x="{x}" y="{yHalo}" width="{barW}" height="{hHalo}" fill="#f59e0b"/>"""));
            if (hSync > 0.3)
                sb.AppendLine(F($"""  <rect x="{x}" y="{ySync}" width="{barW}" height="{hSync}" fill="#ef4444"/>"""));

            double topY = MapBarY(r.MedianTotalMs);
            sb.AppendLine(F($"""  <text class="val" x="{centerX}" y="{topY - 18}" text-anchor="middle">{r.MedianTotalMs:F0} ms</text>"""));
            if (r.Mode == "Paralelo")
                sb.AppendLine(F($"""  <text class="tick" x="{centerX}" y="{topY - 5}" text-anchor="middle" fill="#0f766e" font-weight="600">E={r.EfficiencyPct:F0}%</text>"""));

            sb.AppendLine(F($"""  <text class="tick" x="{centerX}" y="{by0 + bh + 16}" text-anchor="middle" font-weight="600">{label}</text>"""));
            sb.AppendLine(F($"""  <text class="tick" x="{centerX}" y="{by0 + bh + 29}" text-anchor="middle">({sub})</text>"""));
        }

        // Leyenda derecha
        int rLegX = (int)(bx0 + bw - 220), rLegY = (int)by0 + 6;
        sb.AppendLine($"""  <rect x="{rLegX}" y="{rLegY}" width="212" height="72" rx="6" fill="#ffffff" fill-opacity="0.92" stroke="#cbd5e1"/>""");
        sb.AppendLine($"""  <rect x="{rLegX + 10}" y="{rLegY + 11}" width="12" height="12" fill="#3b82f6"/>""");
        sb.AppendLine($"""  <text class="legend" x="{rLegX + 28}" y="{rLegY + 21}">Cómputo local de celdas</text>""");
        sb.AppendLine($"""  <rect x="{rLegX + 10}" y="{rLegY + 30}" width="12" height="12" fill="#f59e0b"/>""");
        sb.AppendLine($"""  <text class="legend" x="{rLegX + 28}" y="{rLegY + 40}">Intercambio Ghost-cells</text>""");
        sb.AppendLine($"""  <rect x="{rLegX + 10}" y="{rLegY + 49}" width="12" height="12" fill="#ef4444"/>""");
        sb.AppendLine($"""  <text class="legend" x="{rLegX + 28}" y="{rLegY + 59}">Barreras + Reducción árbol</text>""");

        sb.AppendLine("</svg>");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(svgPath))!);
        File.WriteAllText(svgPath, sb.ToString(), Encoding.UTF8);
    }

    public static void GenerateEpidemicCurvesSvg(string svgPath, Seq.DailyStats[] history, double empiricalR0, long peakInfected, int peakDay)
    {
        int width = 1120;
        int height = 460;
        int maxDay = history[^1].Day;
        double pop = history[0].Susceptible + history[0].Infected + history[0].Recovered + history[0].Dead;

        var sb = new StringBuilder();
        sb.AppendLine($"""<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}">""");
        sb.AppendLine("""
          <defs>
            <style>
              .bg { fill: #ffffff; }
              .panel { fill: #f8fafc; stroke: #cbd5e1; stroke-width: 1.2; rx: 10; }
              .title { font-family: 'Segoe UI', Arial, sans-serif; font-size: 16.5px; font-weight: 700; fill: #0f172a; }
              .subtitle { font-family: 'Segoe UI', Arial, sans-serif; font-size: 12px; fill: #475569; }
              .axis-label { font-family: 'Segoe UI', Arial, sans-serif; font-size: 12px; font-weight: 600; fill: #334155; }
              .tick { font-family: 'Segoe UI', Arial, sans-serif; font-size: 11px; fill: #475569; }
              .legend { font-family: 'Segoe UI', Arial, sans-serif; font-size: 11.5px; fill: #1e293b; }
              .grid { stroke: #e2e8f0; stroke-width: 1; }
              .axis { stroke: #64748b; stroke-width: 1.4; }
            </style>
          </defs>
          <rect class="bg" x="0" y="0" width="1120" height="460"/>
        """);

        // =================== PANEL IZQUIERDO: CURVAS S, I, R, D y ACUM ===================
        int lx = 20, ly = 18, lw = 530, lh = 424;
        sb.AppendLine($"""  <rect class="panel" x="{lx}" y="{ly}" width="{lw}" height="{lh}"/>""");
        sb.AppendLine($"""  <text class="title" x="{lx + 20}" y="{ly + 32}">Dinámica Epidemiológica SIRD (365 días)</text>""");
        sb.AppendLine($"""  <text class="subtitle" x="{lx + 20}" y="{ly + 50}">Población N = 1,000,000 · Pico activo: {peakInfected:N0} infectados (día {peakDay})</text>""");

        double px0 = lx + 68, py0 = ly + 72, pw = 438, ph = 278;
        double MapDayX(int d) => px0 + (d / (double)maxDay) * pw;
        double MapPopY(double v) => py0 + ph - (v / pop) * ph;

        for (int i = 0; i <= 5; i++)
        {
            double frac = i / 5.0;
            double gy = MapPopY(frac * pop);
            sb.AppendLine(F($"""  <line class="grid" x1="{px0}" y1="{gy}" x2="{px0 + pw}" y2="{gy}"/>"""));
            sb.AppendLine(F($"""  <text class="tick" x="{px0 - 8}" y="{gy + 4}" text-anchor="end">{frac * 100:F0}%</text>"""));
        }
        foreach (int d in new[] { 0, 60, 120, 180, 240, 300, 365 })
        {
            double gx = MapDayX(d);
            sb.AppendLine(F($"""  <line class="grid" x1="{gx}" y1="{py0}" x2="{gx}" y2="{py0 + ph}"/>"""));
            sb.AppendLine(F($"""  <text class="tick" x="{gx}" y="{py0 + ph + 17}" text-anchor="middle">{d}</text>"""));
        }

        sb.AppendLine(F($"""  <line class="axis" x1="{px0}" y1="{py0}" x2="{px0}" y2="{py0 + ph}"/>"""));
        sb.AppendLine(F($"""  <line class="axis" x1="{px0}" y1="{py0 + ph}" x2="{px0 + pw}" y2="{py0 + ph}"/>"""));
        sb.AppendLine(F($"""  <text class="axis-label" x="{px0 + pw / 2}" y="{py0 + ph + 39}" text-anchor="middle">Día de simulación</text>"""));
        sb.AppendLine(F($"""  <text class="axis-label" x="{lx + 20}" y="{py0 + ph / 2}" text-anchor="middle" transform="rotate(-90 {lx + 20} {py0 + ph / 2})">Porcentaje de la población (%)</text>"""));

        string Poly(Func<Seq.DailyStats, double> sel) =>
            string.Join(" ", history.Where((_, i) => i % 2 == 0 || i == history.Length - 1)
                .Select(d => F($"{MapDayX(d.Day)},{MapPopY(sel(d))}")));

        sb.AppendLine($"""  <polyline fill="none" stroke="#64748b" stroke-width="2.4" points="{Poly(d => d.Susceptible)}"/>""");
        sb.AppendLine($"""  <polyline fill="none" stroke="#16a34a" stroke-width="2.4" points="{Poly(d => d.Recovered)}"/>""");
        sb.AppendLine($"""  <polyline fill="none" stroke="#ef4444" stroke-width="2.8" points="{Poly(d => d.Infected)}"/>""");
        sb.AppendLine($"""  <polyline fill="none" stroke="#111827" stroke-width="2.2" points="{Poly(d => d.Dead)}"/>""");
        sb.AppendLine($"""  <polyline fill="none" stroke="#9333ea" stroke-width="2" stroke-dasharray="5,4" points="{Poly(d => d.CumulativeInfected)}"/>""");

        // Marcador del pico
        double pkX = MapDayX(peakDay), pkY = MapPopY(peakInfected);
        sb.AppendLine(F($"""  <circle cx="{pkX}" cy="{pkY}" r="4.5" fill="#ef4444" stroke="#ffffff" stroke-width="1.5"/>"""));

        // Leyenda izquierda
        int lgX = (int)px0 + 12, lgY = (int)py0 + 96;
        sb.AppendLine($"""  <rect x="{lgX}" y="{lgY}" width="166" height="98" rx="6" fill="#ffffff" fill-opacity="0.90" stroke="#cbd5e1"/>""");
        sb.AppendLine($"""  <line x1="{lgX + 10}" y1="{lgY + 16}" x2="{lgX + 30}" y2="{lgY + 16}" stroke="#64748b" stroke-width="2.4"/><text class="legend" x="{lgX + 37}" y="{lgY + 20}">Susceptibles (S)</text>""");
        sb.AppendLine($"""  <line x1="{lgX + 10}" y1="{lgY + 34}" x2="{lgX + 30}" y2="{lgY + 34}" stroke="#ef4444" stroke-width="2.8"/><text class="legend" x="{lgX + 37}" y="{lgY + 38}">Infectados (I)</text>""");
        sb.AppendLine($"""  <line x1="{lgX + 10}" y1="{lgY + 52}" x2="{lgX + 30}" y2="{lgY + 52}" stroke="#16a34a" stroke-width="2.4"/><text class="legend" x="{lgX + 37}" y="{lgY + 56}">Recuperados (R)</text>""");
        sb.AppendLine($"""  <line x1="{lgX + 10}" y1="{lgY + 70}" x2="{lgX + 30}" y2="{lgY + 70}" stroke="#111827" stroke-width="2.2"/><text class="legend" x="{lgX + 37}" y="{lgY + 74}">Fallecidos (D)</text>""");
        sb.AppendLine($"""  <line x1="{lgX + 10}" y1="{lgY + 88}" x2="{lgX + 30}" y2="{lgY + 88}" stroke="#9333ea" stroke-width="2" stroke-dasharray="4,3"/><text class="legend" x="{lgX + 37}" y="{lgY + 92}">Inf. acumulados</text>""");

        // =================== PANEL DERECHO: R_t E INFECTADOS ACTIVOS ===================
        int rx = 570, ry = 18, rw = 530, rh = 424;
        sb.AppendLine($"""  <rect class="panel" x="{rx}" y="{ry}" width="{rw}" height="{rh}"/>""");
        sb.AppendLine($"""  <text class="title" x="{rx + 20}" y="{ry + 32}">Número Reproductivo Efectivo (Rₜ) e Incidencia</text>""");
        sb.AppendLine(F($"""  <text class="subtitle" x="{rx + 20}" y="{ry + 50}">R₀ empírico inicial = {empiricalR0:F2} · Reducción paralela diaria de estadísticas globales</text>"""));

        double qx0 = rx + 62, qy0 = ry + 72, qw = 438, qh = 278;
        double maxRt = 3.5;
        double maxNewInf = Math.Max(1.0, history.Max(d => d.NewInfections));

        double MapDayX2(int d) => qx0 + (d / (double)maxDay) * qw;
        double MapRtY(double rt) => qy0 + qh - (Math.Min(rt, maxRt) / maxRt) * qh;
        double MapIncY(double inc) => qy0 + qh - (inc / (maxNewInf * 1.15)) * qh;

        for (int i = 0; i <= 7; i++)
        {
            double val = i * 0.5;
            double gy = MapRtY(val);
            sb.AppendLine(F($"""  <line class="grid" x1="{qx0}" y1="{gy}" x2="{qx0 + qw}" y2="{gy}"/>"""));
            sb.AppendLine(F($"""  <text class="tick" x="{qx0 - 8}" y="{gy + 4}" text-anchor="end">{val:F1}</text>"""));
        }
        foreach (int d in new[] { 0, 60, 120, 180, 240, 300, 365 })
        {
            double gx = MapDayX2(d);
            sb.AppendLine(F($"""  <line class="grid" x1="{gx}" y1="{qy0}" x2="{gx}" y2="{qy0 + qh}"/>"""));
            sb.AppendLine(F($"""  <text class="tick" x="{gx}" y="{qy0 + qh + 17}" text-anchor="middle">{d}</text>"""));
        }

        // Área sombreada de incidencia diaria (nuevos contagios) escalada de fondo
        var areaSb = new StringBuilder();
        areaSb.AppendFormat(CultureInfo.InvariantCulture, "{0:F1},{1:F1} ", MapDayX2(0), qy0 + qh);
        for (int i = 1; i < history.Length; i += 2)
        {
            areaSb.AppendFormat(CultureInfo.InvariantCulture, "{0:F1},{1:F1} ", MapDayX2(history[i].Day), MapIncY(history[i].NewInfections));
        }
        areaSb.AppendFormat(CultureInfo.InvariantCulture, "{0:F1},{1:F1}", MapDayX2(maxDay), qy0 + qh);
        sb.AppendLine($"""  <polygon fill="#fecaca" fill-opacity="0.55" points="{areaSb}"/>""");

        // Línea umbral R_t = 1.0
        double yOne = MapRtY(1.0);
        sb.AppendLine(F($"""  <line x1="{qx0}" y1="{yOne}" x2="{qx0 + qw}" y2="{yOne}" stroke="#dc2626" stroke-width="1.6" stroke-dasharray="6,4"/>"""));
        sb.AppendLine(F($"""  <text class="tick" x="{qx0 + qw - 6}" y="{yOne - 5}" text-anchor="end" fill="#dc2626" font-weight="700">Umbral epidémico Rₜ = 1.0</text>"""));

        // Curva R_t (media móvil de 7 días para lectura limpia + serie cruda desde día 5)
        var rtPts = new StringBuilder();
        for (int i = 5; i < history.Length; i += 2)
        {
            int wStart = Math.Max(1, i - 3);
            int wEnd = Math.Min(history.Length - 1, i + 3);
            double avgRt = 0;
            for (int k = wStart; k <= wEnd; k++) avgRt += history[k].EffectiveR;
            avgRt /= (wEnd - wStart + 1);
            rtPts.AppendFormat(CultureInfo.InvariantCulture, "{0:F1},{1:F1} ", MapDayX2(history[i].Day), MapRtY(avgRt));
        }
        sb.AppendLine($"""  <polyline fill="none" stroke="#0284c7" stroke-width="2.6" points="{rtPts.ToString().Trim()}"/>""");

        sb.AppendLine(F($"""  <line class="axis" x1="{qx0}" y1="{qy0}" x2="{qx0}" y2="{qy0 + qh}"/>"""));
        sb.AppendLine(F($"""  <line class="axis" x1="{qx0}" y1="{qy0 + qh}" x2="{qx0 + qw}" y2="{qy0 + qh}"/>"""));
        sb.AppendLine(F($"""  <text class="axis-label" x="{qx0 + qw / 2}" y="{qy0 + qh + 39}" text-anchor="middle">Día de simulación</text>"""));
        sb.AppendLine(F($"""  <text class="axis-label" x="{rx + 20}" y="{qy0 + qh / 2}" text-anchor="middle" transform="rotate(-90 {rx + 20} {qy0 + qh / 2})">Número reproductivo efectivo Rₜ</text>"""));

        // Leyenda derecha
        int rlgX = (int)(qx0 + qw - 210), rlgY = (int)qy0 + 10;
        sb.AppendLine($"""  <rect x="{rlgX}" y="{rlgY}" width="202" height="58" rx="6" fill="#ffffff" fill-opacity="0.92" stroke="#cbd5e1"/>""");
        sb.AppendLine($"""  <line x1="{rlgX + 10}" y1="{rlgY + 18}" x2="{rlgX + 30}" y2="{rlgY + 18}" stroke="#0284c7" stroke-width="2.6"/>""");
        sb.AppendLine($"""  <text class="legend" x="{rlgX + 36}" y="{rlgY + 22}">Rₜ (media móvil 7 días)</text>""");
        sb.AppendLine($"""  <rect x="{rlgX + 10}" y="{rlgY + 32}" width="20" height="12" fill="#fecaca" stroke="#ef4444" stroke-width="0.7"/>""");
        sb.AppendLine($"""  <text class="legend" x="{rlgX + 36}" y="{rlgY + 42}">Incidencia diaria (escala rel.)</text>""");

        sb.AppendLine("</svg>");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(svgPath))!);
        File.WriteAllText(svgPath, sb.ToString(), Encoding.UTF8);
    }

    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
