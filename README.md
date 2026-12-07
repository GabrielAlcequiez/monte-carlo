# Simulación Monte-Carlo Paralela de Epidemias (Modelo SIRD 2-D)

Implementación en **C# (.NET 10)** de un modelo epidemiológico estocástico **SIRD** (*Susceptible–Infectado–Recuperado–Muerto*) sobre una grilla bidimensional de **$1{,}000 \times 1{,}000$ celdas ($1{,}000{,}000$ personas)** durante **365 días**, comparando una versión secuencial de referencia contra una versión paralela con **descomposición en bloques 2-D, *ghost-cells* (halos de frontera) y reducción paralela en árbol binario**.

---

## Estructura del Repositorio

```text
monte-carlo/
├── MonteCarloSIR.sln                      # Solución .NET 10
├── README.md                              # Esta guía
├── secuencial/                            # Código secuencial independiente + validación
│   ├── Secuencial.csproj
│   ├── Program.cs                         # CLI secuencial (--validate, --rows, --days, etc.)
│   ├── SirdSequential.cs                  # Motor SIRD 2-D con doble búfer y borde fijo
│   ├── FastRng.cs                         # PRNG determinista basado en contador (SplitMix64)
│   └── ValidationTests.cs                 # 7 pruebas de validación en grillas pequeñas (11x11, 20x20)
├── paralelo/                              # Código paralelo independiente
│   ├── Paralelo.csproj
│   ├── Program.cs                         # CLI paralelo (--cores 1|2|4|8)
│   ├── GridPartitioner.cs                 # División de grilla 2-D en bloques equilibrados (Px × Py)
│   ├── SirdParallel.cs                    # Búferes locales por bloque + intercambio de ghost-cells
│   ├── ParallelReducer.cs                 # FastBarrier (sense-reversing) + reducción en árbol binario
│   └── FastRng.cs                         # Mismo PRNG determinista por coordenada (t, r, c)
├── experimentos/                          # Suite de benchmarks, gráficas y generación de GIF
│   ├── Experimentos.csproj
│   ├── Program.cs                         # Ejecuta validación, strong scaling, CSVs, SVG y GIF
│   ├── ScalingBenchmark.cs                # Strong scaling (1, 2, 4, 8 núcleos) + verificación exacta
│   ├── ChartGenerator.cs                  # Gráficas vectoriales de speed-up y curvas SIRD
│   └── GifSideBySideGenerator.cs          # Codificador GIF89a puro para animación side-by-side
├── resultados/                            # Entregables numéricos y visuales generados
│   ├── strong_scaling.csv                 # Tiempos, desglose, speed-up y eficiencia
│   ├── estadisticas_diarias_seq.csv       # Serie diaria S, I, R, D, acumulados y R_t (secuencial)
│   ├── estadisticas_diarias_par.csv       # Serie diaria S, I, R, D, acumulados y R_t (paralelo 8 cores)
│   ├── grafica_speedup.png / .svg         # Gráfica Strong Scaling (Speed-up + desglose por fase)
│   ├── grafica_curvas_sird.png / .svg     # Curvas epidemiológicas SIRD + R_t
│   ├── brote_side_by_side.gif             # Animación comparando Secuencial vs. Paralelo (123 frames)
│   └── preview_side_by_side_pico.png      # Fotograma de referencia cerca del pico (día 228)
└── informe/                               # Informe técnico de 4 páginas
    ├── informe_sir_paralelo.md            # Versión Markdown
    └── informe_sir_paralelo.pdf           # Versión PDF maquetada en 4 páginas
```

---

## Requisitos

- **Windows 10/11 (x64)**
- **.NET 10 SDK** (verificado con `.NET SDK 10.0.403`). No se requieren paquetes NuGet ni dependencias externas.

---

## Cómo Compilar y Ejecutar

Desde la carpeta raíz (`d:\Development\monte-carlo`):

### 1. Compilar toda la solución (modo Release)
```powershell
dotnet build MonteCarloSIR.sln -c Release
```

### 2. Ejecutar validación en casos pequeños y corrida secuencial ($1000 \times 1000$, 365 días)
```powershell
dotnet run --project secuencial -c Release -- --validate --rows 1000 --cols 1000 --days 365 --csv resultados/estadisticas_diarias_seq.csv
```

### 3. Ejecutar versión paralela (configurable para 1, 2, 4 u 8 núcleos)
```powershell
dotnet run --project paralelo -c Release -- --cores 8 --rows 1000 --cols 1000 --days 365 --csv resultados/estadisticas_diarias_par.csv
```

### 4. Reproducir todos los experimentos (validación + strong scaling + CSVs + gráficas + GIF)
```powershell
dotnet run --project experimentos -c Release -- .
```

### Parámetros opcionales disponibles en `secuencial` y `paralelo`
| Parámetro | Valor por defecto | Descripción |
| :--- | :--- | :--- |
| `--rows`, `--cols` | `1000`, `1000` | Dimensiones de la grilla 2-D ($N = 1{,}000{,}000$ personas) |
| `--days` | `365` | Horizonte de simulación en días |
| `--pinf` | `0.12` | Probabilidad diaria de contagio por vecino infectado |
| `--prec` | `0.08` | Probabilidad diaria de recuperación ($I \to R$) |
| `--pdie` | `0.005` | Probabilidad diaria de fallecimiento ($I \to D$) |
| `--seed` | `20260412` | Semilla base del PRNG determinista `SplitMix64` |
| `--cores` | `4` *(solo paralelo)* | Número de núcleos/bloques (`1`, `2`, `4`, `8`, ...) |
| `--validate` | *(solo secuencial)* | Ejecuta las 7 pruebas unitarias en grillas pequeñas |

---

## Resumen de Resultados

Hardware de prueba: **AMD Ryzen 5 7645HX** (6 núcleos físicos / 12 hilos SMT), Windows 11 x64, `.NET 10.0.14` (Release).

### 1. Strong Scaling ($1{,}000 \times 1{,}000$, 365 días, mediana de 3 corridas tras warm-up JIT)

| Modo | Núcleos | Bloques | Mediana (ms) | Cómputo (ms) | Ghost-cells (ms) | Sync+Reducción (ms) | Speed-up ($T_1/T_p$) | Eficiencia | Diff vs. Seq |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Secuencial | 1 | `1×1` | 1,181.21 | 1,181.21 | 0.00 | 0.00 | 1.08× | 100.0% | 0 celdas |
| Paralelo | 1 | `1×1` | 1,276.77 | 1,276.66 | 0.03 | 0.03 | **1.00×** | 100.0% | 0 celdas |
| Paralelo | 2 | `2×1` | 877.00 | 862.45 | 0.06 | 14.31 | **1.46×** | 72.8% | 0 celdas |
| Paralelo | 4 | `2×2` | 551.68 | 471.83 | 0.77 | 82.13 | **2.31×** | 57.9% | 0 celdas |
| Paralelo | 8 | `4×2` | **298.89** | 255.42 | 0.54 | 39.96 | **4.27×** | 53.4% | **0 celdas** |

### 2. Resultados Epidemiológicos (idénticos en Secuencial y Paralelo)
- **Población inicial:** $1{,}000{,}000$ personas ($108$ infectados iniciales en 12 focos $3 \times 3$).
- **Pico de infectados activos:** **$46{,}752$** personas en el **día 235** ($R_t = 1.004$).
- **Estado final (día 365):** $S = 124{,}706$ ($12.47\%$) | $I = 18{,}586$ ($1.86\%$) | $R = 806{,}240$ ($80.62\%$) | $D = 50{,}468$ ($5.05\%$).
- **Infectados acumulados:** **$875{,}294$** ($87.53\%$ de la población).
- **$R_0$ empírico inicial:** **$2.18$** (frente al límite de campo medio $11.29$, reducido por el apantallamiento espacial de la grilla 2-D).
- **Letalidad observada en casos cerrados:** $5.891\%$ (frente a la probabilidad teórica exacta $\frac{0.005}{0.085} = 5.882\%$).

### 3. Visualizaciones Generadas
- **Gráfica de Strong Scaling:** [resultados/grafica_speedup.png](resultados/grafica_speedup.png)
- **Curvas SIRD y $R_t$:** [resultados/grafica_curvas_sird.png](resultados/grafica_curvas_sird.png)
- **Animación side-by-side:** [resultados/brote_side_by_side.gif](resultados/brote_side_by_side.gif)
- **Informe completo (4 páginas):** [informe/informe_sir_paralelo.pdf](informe/informe_sir_paralelo.pdf)
