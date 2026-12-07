using System.Runtime.CompilerServices;

namespace MonteCarloSIR.Paralelo;

/// <summary>
/// Generador pseudoaleatorio determinista basado en contador (SplitMix64).
/// Idéntico al de la versión secuencial para garantizar equivalencia exacta celda por celda
/// independientemente del número de núcleos o de la descomposición en bloques.
/// </summary>
public static class FastRng
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double NextDouble(ulong seed, int day, int row, int col)
    {
        ulong x = seed + (ulong)(uint)day * 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x += (((ulong)(uint)row << 32) | (uint)col) * 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        x ^= x >> 31;
        return (x >> 11) * (1.0 / (1UL << 53));
    }
}
