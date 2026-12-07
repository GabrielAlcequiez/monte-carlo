namespace MonteCarloSIR.Paralelo;

/// <summary>
/// Estadísticas parciales calculadas por un bloque en un día.
/// </summary>
public struct BlockDailyPartial
{
    public long Susceptible;
    public long Infected;
    public long Recovered;
    public long Dead;
    public long NewInfections;
    public long NewRecovered;
    public long NewDeaths;

    public void Add(in BlockDailyPartial other)
    {
        Susceptible += other.Susceptible;
        Infected += other.Infected;
        Recovered += other.Recovered;
        Dead += other.Dead;
        NewInfections += other.NewInfections;
        NewRecovered += other.NewRecovered;
        NewDeaths += other.NewDeaths;
    }
}

/// <summary>
/// Reducción paralela en árbol binario (O(log2 P) etapas) usando Parallel.For.
/// Combina los conteos parciales de todos los bloques en el total global sin usar bloqueos ('lock').
/// </summary>
public static class ParallelReducer
{
    public static BlockDailyPartial TreeReduce(BlockDailyPartial[] partials, ParallelOptions options)
    {
        int n = partials.Length;
        if (n == 1) return partials[0];

        // En cada nivel del árbol binario: stride = 1, 2, 4, ... < n
        // Cada bloque par de este nivel suma el resultado de su compañero (i + stride).
        for (int stride = 1; stride < n; stride <<= 1)
        {
            int step = stride << 1;
            int pairs = (n + step - 1) / step;

            Parallel.For(0, pairs, options, p =>
            {
                int i = p * step;
                int partner = i + stride;
                if (partner < n)
                {
                    partials[i].Add(in partials[partner]);
                }
            });
        }

        return partials[0];
    }
}
