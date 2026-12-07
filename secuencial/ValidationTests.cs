namespace MonteCarloSIR.Secuencial;

/// <summary>
/// Suite de pruebas unitarias y de validación en casos pequeños (10x10 y 20x20)
/// para comprobar la corrección matemática del modelo secuencial antes de escalarlo a 1000x1000.
/// </summary>
public static class ValidationTests
{
    public static bool RunAll()
    {
        Console.WriteLine("=== VALIDACIÓN DE LA IMPLEMENTACIÓN SECUENCIAL (CASOS PEQUEÑOS) ===");
        bool allPassed = true;

        allPassed &= RunTest("1. Conservación estricta de población (S+I+R+D = N^2) en 20x20", TestPopulationConservation);
        allPassed &= RunTest("2. Caso límite PInfect = 0 (cero contagios nuevos)", TestZeroInfection);
        allPassed &= RunTest("3. Caso determinista PInfect = 1, PRec = 0, PDie = 0 (frente de Chebyshev exacto)", TestDeterministicWavefront);
        allPassed &= RunTest("4. Caso límite PRecover = 1 (recuperación total en 1 día)", TestImmediateRecovery);
        allPassed &= RunTest("5. Caso límite PDie = 1 (mortalidad total en 1 día)", TestImmediateDeath);
        allPassed &= RunTest("6. Monotonicidad de estados absorbentes (R y D nunca disminuyen)", TestMonotonicAbsorbingStates);
        allPassed &= RunTest("7. Reproducibilidad determinista con misma semilla", TestDeterminism);

        Console.WriteLine(allPassed
            ? ">>> TODAS LAS PRUEBAS DE VALIDACIÓN SECUENCIAL PASARON CORRECTAMENTE (7/7)."
            : ">>> ERROR: ALGUNA PRUEBA DE VALIDACIÓN FALLÓ.");
        Console.WriteLine();
        return allPassed;
    }

    private static bool RunTest(string name, Func<(bool ok, string detail)> test)
    {
        var (ok, detail) = test();
        Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {name} -> {detail}");
        return ok;
    }

    private static (bool, string) TestPopulationConservation()
    {
        var cfg = new SirdConfig(Rows: 20, Cols: 20, Days: 60, PInfect: 0.15, PRecover: 0.08, PDie: 0.01, Seed: 42);
        var res = new SirdSequentialEngine(cfg).Run();
        long expected = 20 * 20;

        foreach (var d in res.History)
        {
            long sum = d.Susceptible + d.Infected + d.Recovered + d.Dead;
            if (sum != expected)
                return (false, $"Día {d.Day}: S+I+R+D = {sum}, esperado {expected}");
        }
        var last = res.History[^1];
        return (true, $"N=400 conservado los 60 días (final: S={last.Susceptible}, I={last.Infected}, R={last.Recovered}, D={last.Dead})");
    }

    private static (bool, string) TestZeroInfection()
    {
        var cfg = new SirdConfig(Rows: 15, Cols: 15, Days: 30, PInfect: 0.0, PRecover: 0.1, PDie: 0.05, Seed: 123);
        var res = new SirdSequentialEngine(cfg).Run();
        foreach (var d in res.History)
        {
            if (d.NewInfections != 0 || d.CumulativeInfected != 1)
                return (false, $"Día {d.Day}: nuevos contagios={d.NewInfections}, acum={d.CumulativeInfected}");
        }
        return (true, "0 contagios nuevos durante 30 días, CumulativeInfected = 1");
    }

    private static (bool, string) TestDeterministicWavefront()
    {
        // En grilla 11x11 con 1 infectado en el centro (5,5), con vecindad de Moore y PInfect=1:
        // en el día t (0 <= t <= 5), el cuadrado infectado tiene lado (2t + 1), es decir (2t + 1)^2 infectados exactos.
        var cfg = new SirdConfig(Rows: 11, Cols: 11, Days: 5, PInfect: 1.0, PRecover: 0.0, PDie: 0.0, Seed: 7);
        var res = new SirdSequentialEngine(cfg).Run();

        for (int t = 0; t <= 5; t++)
        {
            long expectedI = (2L * t + 1) * (2L * t + 1);
            if (res.History[t].Infected != expectedI)
                return (false, $"Día {t}: infectados={res.History[t].Infected}, esperado={expectedI}");
        }
        return (true, "Frente de onda exacto: 1 -> 9 -> 25 -> 49 -> 81 -> 121 infectados");
    }

    private static (bool, string) TestImmediateRecovery()
    {
        var cfg = new SirdConfig(Rows: 11, Cols: 11, Days: 2, PInfect: 0.0, PRecover: 1.0, PDie: 0.0, Seed: 99);
        var res = new SirdSequentialEngine(cfg).Run();
        bool ok = res.History[1].Infected == 0 && res.History[1].Recovered == 1 && res.History[1].Dead == 0;
        return (ok, $"Día 1: I={res.History[1].Infected}, R={res.History[1].Recovered}, D={res.History[1].Dead}");
    }

    private static (bool, string) TestImmediateDeath()
    {
        var cfg = new SirdConfig(Rows: 11, Cols: 11, Days: 2, PInfect: 0.0, PRecover: 0.0, PDie: 1.0, Seed: 99);
        var res = new SirdSequentialEngine(cfg).Run();
        bool ok = res.History[1].Infected == 0 && res.History[1].Recovered == 0 && res.History[1].Dead == 1;
        return (ok, $"Día 1: I={res.History[1].Infected}, R={res.History[1].Recovered}, D={res.History[1].Dead}");
    }

    private static (bool, string) TestMonotonicAbsorbingStates()
    {
        var cfg = new SirdConfig(Rows: 20, Cols: 20, Days: 80, PInfect: 0.14, PRecover: 0.07, PDie: 0.02, Seed: 555);
        var res = new SirdSequentialEngine(cfg).Run();
        for (int t = 1; t <= cfg.Days; t++)
        {
            if (res.History[t].Recovered < res.History[t - 1].Recovered)
                return (false, $"R disminuyó en día {t}");
            if (res.History[t].Dead < res.History[t - 1].Dead)
                return (false, $"D disminuyó en día {t}");
            if (res.History[t].Susceptible > res.History[t - 1].Susceptible)
                return (false, $"S aumentó en día {t}");
            if (res.History[t].CumulativeInfected < res.History[t - 1].CumulativeInfected)
                return (false, $"Infectados acumulados disminuyó en día {t}");
        }
        return (true, "S no creciente; R, D y acumulados no decrecientes en los 80 días");
    }

    private static (bool, string) TestDeterminism()
    {
        var cfg = new SirdConfig(Rows: 20, Cols: 20, Days: 50, PInfect: 0.12, PRecover: 0.08, PDie: 0.005, Seed: 2026);
        var r1 = new SirdSequentialEngine(cfg).Run();
        var r2 = new SirdSequentialEngine(cfg).Run();
        bool sameGrid = r1.FinalGrid.AsSpan().SequenceEqual(r2.FinalGrid);
        bool sameStats = r1.History[^1] == r2.History[^1];
        return (sameGrid && sameStats, $"Misma grilla final: {sameGrid}, mismas estadísticas: {sameStats}");
    }
}
