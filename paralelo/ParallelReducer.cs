using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MonteCarloSIR.Paralelo;

/// <summary>
/// Barrera centralizada sense-reversing de baja latencia basada en SpinWait.
/// Reduce drásticamente el overhead de sincronización por día frente a eventos del kernel,
/// manteniendo seguridad total bajo memoria compartida y cediendo CPU si hay contención.
/// </summary>
public sealed class FastBarrier
{
    private readonly int _participants;
    private int _count;
    private int _sense;

    public FastBarrier(int participants)
    {
        if (participants < 1) throw new ArgumentOutOfRangeException(nameof(participants));
        _participants = participants;
        _count = participants;
        _sense = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SignalAndWait()
    {
        if (_participants <= 1) return;

        int localSense = Volatile.Read(ref _sense) ^ 1;
        if (Interlocked.Decrement(ref _count) == 0)
        {
            Volatile.Write(ref _count, _participants);
            Volatile.Write(ref _sense, localSense);
        }
        else
        {
            var spinner = new SpinWait();
            while (Volatile.Read(ref _sense) != localSense)
            {
                // sleep1Threshold: -1 evita Thread.Sleep(1) (que en Windows duerme 15.6 ms por tick)
                // y usa solo spin + Thread.Yield()/Sleep(0) para despertar en microsegundos.
                spinner.SpinOnce(sleep1Threshold: -1);
            }
        }
    }
}

/// <summary>
/// Acumulador parcial diario por trabajador, alineado a 128 bytes para eliminar
/// por completo el 'false sharing' entre líneas de caché de distintos núcleos.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 128)]
public struct BlockDailyPartial
{
    [FieldOffset(0)]  public long Susceptible;
    [FieldOffset(8)]  public long Infected;
    [FieldOffset(16)] public long Recovered;
    [FieldOffset(24)] public long Dead;
    [FieldOffset(32)] public long NewInfections;
    [FieldOffset(40)] public long NewRecovered;
    [FieldOffset(48)] public long NewDeaths;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddInPlace(in BlockDailyPartial other)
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
/// Reducción paralela en árbol binario (O(log2 P) etapas) para combinar las estadísticas
/// parciales de todos los bloques en el total global del día sin usar bloqueos ('lock').
/// </summary>
public static class ParallelReducer
{
    /// <summary>
    /// Ejecuta la reducción en árbol binario sobre el arreglo 'partials' de longitud P.
    /// Al regresar de este método, todos los hilos están sincronizados y partials[0]
    /// contiene la suma global exacta de todos los bloques.
    /// </summary>
    public static void TreeReduce(BlockDailyPartial[] partials, int workerId, int workerCount, FastBarrier? barrier)
    {
        if (workerCount <= 1 || barrier is null)
            return;

        // Etapas del árbol binario: stride = 1, 2, 4, ... < workerCount
        // En cada nivel, los hilos con índice múltiplo de (2 * stride) suman el slot (workerId + stride).
        for (int stride = 1; stride < workerCount; stride <<= 1)
        {
            if ((workerId & ((stride << 1) - 1)) == 0)
            {
                int partner = workerId + stride;
                if (partner < workerCount)
                {
                    partials[workerId].AddInPlace(in partials[partner]);
                }
            }
            barrier.SignalAndWait();
        }
    }
}
