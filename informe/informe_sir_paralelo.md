# Simulación Monte-Carlo Paralela de Epidemias (Modelo SIRD en Grilla 2-D)

**Entorno:** C# / .NET 10 (x64, Release) · **Hardware:** AMD Ryzen 5 7645HX (6 núcleos físicos / 12 hilos SMT) · **Escala:** $1{,}000 \times 1{,}000$ celdas ($1{,}000{,}000$ personas) × $365$ días ($3.65 \times 10^8$ actualizaciones celda-día).

---

## 1. Introducción y Modelo Matemático

La modelación espacial estocástica de epidemias mediante métodos **Monte-Carlo** permite capturar fenómenos locales —como la formación de frentes de onda, el apantallamiento geográfico y la variabilidad aleatoria de contagios— que los modelos diferenciales agregados asumen homogéneos. Sin embargo, simular poblaciones de un millón de individuos durante un año requiere 365 millones de evaluaciones de vecindad y muestreos aleatorios, lo que motiva el uso de cómputo paralelo.

### 1.1 Formulación del Modelo SIRD Discreto en Grilla 2-D

El dominio espacial se representa como una malla bidimensional $\Omega = \{0, \dots, N-1\}^2$ con $N = 1{,}000$ ($|\Omega| = 10^6$ individuos). Cada celda $(r, c) \in \Omega$ en el día discreto $t \in \{0, 1, \dots, 365\}$ ocupa exactamente uno de cuatro estados excluyentes:

$$X_{r,c}^{(t)} \in \{\text{S (Susceptible)},\; \text{I (Infectado)},\; \text{R (Recuperado)},\; \text{D (Fallecido)}\}$$

La evolución es **síncrona** (el estado del día $t$ depende únicamente de la configuración completa en $t-1$) bajo **vecindad de Moore** ($\mathcal{N}_8(r,c)$, los 8 vecinos adyacentes con fronteras fijas aisladas). Sea $k_{r,c}^{(t-1)} = \sum_{(i,j)\in\mathcal{N}_8(r,c)} \mathbb{I}\!\left[X_{i,j}^{(t-1)} = \text{I}\right]$ el número de vecinos infectados. Las reglas de transición estocástica son:

1. **Contagio ($\text{S} \to \text{I}$):** Asumiendo contactos diarios independientes con probabilidad elemental $p_{\text{inf}}$ por cada vecino infectado:
   $$P\!\left(X_{r,c}^{(t)} = \text{I} \;\middle|\; X_{r,c}^{(t-1)} = \text{S},\; k\right) = 1 - (1 - p_{\text{inf}})^k$$
2. **Resolución de infección ($\text{I} \to \text{R}$ ó $\text{I} \to \text{D}$):** Con eventos diarios mutuamente excluyentes ($p_{\text{rec}} + p_{\text{die}} \le 1$) y una variable uniforme $u \sim \mathcal{U}(0,1)$:
   $$X_{r,c}^{(t)} = \begin{cases} \text{D} & \text{si } u < p_{\text{die}} \\ \text{R} & \text{si } p_{\text{die}} \le u < p_{\text{die}} + p_{\text{rec}} \\ \text{I} & \text{en otro caso} \end{cases}$$
3. **Estados absorbentes:** $\text{R}$ y $\text{D}$ permanecen invariantes, garantizando la conservación estricta $S(t) + I(t) + R(t) + D(t) = N^2$ en todo día $t$.

### 1.2 Estadísticas Globales y Número Reproductivo ($R_0$ y $R_t$)

Al cierre de cada día se consolidan los conteos globales $S(t), I(t), R(t), D(t)$, los **infectados acumulados** $I_{\text{acum}}(t) = I(0) + \sum_{\tau=1}^t \Delta I_{\text{nuevos}}(\tau)$ y el **número reproductivo efectivo diario**:

$$R_t = \frac{\Delta I_{\text{nuevos}}(t)}{I(t-1)\cdot(p_{\text{rec}} + p_{\text{die}})}$$

El **$R_0$ empírico inicial** se estima agregando $\Delta I_{\text{nuevos}}(t)$ sobre los primeros 25 días activos (mientras $S/N \ge 0.90$), y se contrasta con el límite teórico de mezcla homogénea $R_{0,\text{campo medio}} = \frac{8 p_{\text{inf}}}{p_{\text{rec}} + p_{\text{die}}}$.

### 1.3 Parámetros Experimentales Base

| Parámetro | Símbolo | Valor | Interpretación epidemiológica |
| :--- | :---: | :---: | :--- |
| Dimensión de la grilla | $N \times N$ | $1{,}000 \times 1{,}000$ | $1{,}000{,}000$ habitantes (1 byte/celda = 1 MB por búfer) |
| Horizonte temporal | $T$ | $365$ días | 1 año completo ($3.65 \times 10^8$ actualizaciones) |
| Condición inicial | $I(0)$ | $108$ personas | 12 focos $3 \times 3$ distribuidos en la grilla |
| Prob. contagio / contacto | $p_{\text{inf}}$ | $0.12$ | $P(\text{contagio}\mid k=1)=12\%$, $P(\cdot\mid k=3)=31.85\%$ |
| Prob. recuperación diaria | $p_{\text{rec}}$ | $0.08$ | Duración media infecciosa $1/(p_{\text{rec}}+p_{\text{die}}) \approx 11.8$ días |
| Prob. fallecimiento diario | $p_{\text{die}}$ | $0.005$ | Letalidad esperada en casos cerrados: $0.005/0.085 = 5.882\%$ |

---

## 2. Arquitectura de Paralelización, *Ghost-Cells* y Validación

### 2.1 Implementación Secuencial y Validación en Casos Pequeños

La implementación de referencia (`secuencial/SirdSequential.cs`) emplea doble búfer (`current` y `next`) con borde fijo de 1 celda y una tabla precalculada de 9 entradas para $1-(1-p_{\text{inf}})^k$. La suite `ValidationTests.cs` verificó **7 invariantes en grillas pequeñas ($11\times 11$, $15\times 15$ y $20\times 20$)**: conservación exacta de población, $p_{\text{inf}}=0$, frente determinista exacto de Chebyshev $(2t+1)^2 \implies 1, 9, 25, 49, 81, 121$, recuperación y mortalidad inmediatas, monotonicidad de estados absorbentes y reproducibilidad determinista (**7/7 PASS**).

### 2.2 Descomposición en Bloques Horizontales (`P × 1`), *Ghost-Cells* y `Parallel.For`

El motor paralelo (`paralelo/SirdParallel.cs`) particiona el dominio en $P$ bloques horizontales equilibrados (`1×1`, `2×1`, `4×1`, `8×1`). Cada bloque posee su **propia memoria local contigua** de dimensiones `(RowCount + 2) × (Cols + 2)`, donde la fila `0` y la fila `RowCount + 1` actúan como **ghost-cells** (halos) para comunicarse con los bloques Norte y Sur. Al ser franjas completas de ancho `Cols`, copiar únicamente esas dos filas contiguas mediante `Buffer.BlockCopy` cubre automáticamente los 8 vecinos de la vecindad de Moore sin requerir bucles separados para columnas ni esquinas, y con $P=8$ cada bloque ocupa $\approx 127\text{ KB}$ (ajustándose íntegramente en la caché L2 privada).

El ciclo diario se orquesta limpiamente mediante `Parallel.For` (con `MaxDegreeOfParallelism = P`):
1. **Fase 1 — Intercambio de *Ghost-Cells*:** Cada bloque copia en paralelo la fila fronteriza de su vecino Norte y Sur hacia sus filas fantasma.
2. **Fase 2 — Actualización local + PRNG determinista:** Cada hilo actualiza sus filas interiores leyendo únicamente su búfer local. El número aleatorio de cada celda se calcula con un PRNG basado en contador sin estado (`SplitMix64(seed, day, r, c)`), eliminando contención y garantizando **equivalencia bit-a-bit** frente al secuencial para cualquier $P$.
3. **Fase 3 — Swap $O(1)$ y Reducción Paralela en Árbol Binario:** Tras intercambiar `Current <-> Next`, `ParallelReducer.TreeReduce` combina los conteos parciales de los $P$ bloques en $\lceil \log_2 P \rceil$ etapas paralelas sin bloqueos (`lock`), consolidando $S, I, R, D$, infectados acumulados y $R_t / R_0$.

---

## 3. Análisis Experimental de *Strong Scaling*

Se evaluó el *strong scaling* manteniendo fija la grilla ($1{,}000 \times 1{,}000$, 365 días) para $P \in \{1, 2, 4, 8\}$ núcleos sobre un **AMD Ryzen 5 7645HX** (6 núcleos físicos / 12 hilos SMT, `.NET 10.0.14` Release), reportando la mediana de 3 repeticiones tras *warm-up* JIT. Todas las ejecuciones paralelas verificaron **`0` celdas distintas** respecto a la corrida secuencial.

| Modo | Núcleos ($P$) | Bloques | Mediana (ms) | Cómputo (ms) | Ghost-cells (ms) | Reducción (ms) | Speed-up ($T_1/T_p$) | Speed-up ($T_{\text{seq}}/T_p$) | Eficiencia | Diff |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Secuencial | 1 | `1×1` | 1,453.87 | 1,453.87 | 0.00 | 0.00 | 0.91× | 1.00× | 100.0% | 0 |
| Paralelo | 1 | `1×1` | 1,319.03 | 1,318.71 | 0.01 | 0.24 | **1.00×** | 1.10× | 100.0% | 0 |
| Paralelo | 2 | `2×1` | 941.19 | 936.30 | 1.17 | 3.77 | **1.40×** | 1.54× | 70.1% | 0 |
| Paralelo | 4 | `4×1` | 529.50 | 525.72 | 0.99 | 2.72 | **2.49×** | 2.75× | 62.3% | 0 |
| Paralelo | 8 | `8×1` | **290.03** | 285.05 | 1.44 | 3.19 | **4.55×** | **5.01×** | 56.8% | 0 |

![Gráfica Strong Scaling](../resultados/grafica_speedup.png)

### Interpretación de Resultados y Ley de Amdahl

1. **Overhead mínimo de comunicación y reducción ($<1.6\%$):** En 8 núcleos, el intercambio de *ghost-cells* consume solo **1.44 ms** ($0.50\%$) y la reducción paralela en árbol **3.19 ms** ($1.10\%$) sobre todo el año simulado; más del **98%** del tiempo corresponde a cómputo útil.
2. **Desbalanceo espacial de frentes activos:** Solo las celdas susceptibles con vecinos infectados ($k>0$) y las celdas infectadas invocan `FastRng.NextDouble`. Las franjas con mayor actividad epidémica tardan ligeramente más que las inactivas, generando esperas implícitas al cierre de cada `Parallel.For` diario. Dividir en 8 franjas más angostas reparte mejor los 12 focos iniciales y mantiene cada bloque en caché L2 privada.
3. **Ley de Amdahl y límite de núcleos físicos (SMT):** Con $S(8) = 4.55\times$ respecto a 1 núcleo paralelo ($5.01\times$ respecto al secuencial), la fracción paralelizable efectiva estimada por la Ley de Amdahl es **$f \approx 89.2\%$**. Dado que el Ryzen 5 7645HX cuenta con **6 núcleos físicos** (12 hilos SMT), pasar de 4 a 8 hilos cruza el límite físico hacia hilos lógicos SMT que comparten unidades de ejecución y reducen la frecuencia turbo sostenida.

---

## 4. Dinámica Epidemiológica, Visualización y Conclusiones

### 4.1 Evolución del Brote SIRD y Validación de $R_0$

Los 12 focos iniciales ($108$ personas) generan ondas radiales que colisionan entre los días 180 y 260, alcanzando un pico de **$46{,}752$ infectados simultáneos en el día 235** y cerrando el año con **$875{,}294$ infectados acumulados ($87.53\%$)**, **$806{,}240$ recuperados** y **$50{,}468$ fallecidos**.

![Curvas SIRD y Rt](../resultados/grafica_curvas_sird.png)

- **Apantallamiento espacial de $R_0$:** Frente al límite teórico de campo medio $R_{0,\text{teórico}} = 11.29$, el **$R_0$ empírico inicial** en la grilla 2-D resulta **$2.18$**, y $R_t$ cruza exactamente **$1.004$** en el día del pico (día 235). Esto refleja el agotamiento local de susceptibles detrás de cada frente activo.
- **Convergencia Monte-Carlo de la letalidad:** La letalidad observada en casos cerrados al día 365 es $\frac{50{,}468}{806{,}240 + 50{,}468} = 5.891\%$, a solo **$0.009$ puntos porcentuales** del valor analítico exacto $5.882\%$.

### 4.2 Verificación Visual *Side-by-Side*

La animación entregada (`resultados/brote_side_by_side.gif`, 123 fotogramas, 0.64 MB, generada con **SixLabors.ImageSharp**) compara lado a lado la corrida secuencial (izquierda) y la paralela de 8 núcleos con las fronteras punteadas de los `8×1` bloques (derecha), demostrando que las ondas epidémicas atraviesan los límites de *ghost-cells* sin discontinuidad (`DIFF = 0 CELDAS`).

![Comparación side-by-side día 228](../resultados/preview_side_by_side_pico.png)

### 4.3 Conclusiones

1. Se validó el modelo secuencial en 7 pruebas de casos pequeños y se verificó equivalencia bit-a-bit (**0 celdas distintas en $10^6$**) entre secuencial y paralelo en 1, 2, 4 y 8 núcleos gracias a `SplitMix64`.
2. La arquitectura simplificada con `Parallel.For`, bloques horizontales con *ghost-cells* vía `Buffer.BlockCopy` ($0.5\%$ de overhead) y reducción en árbol binario alcanzó un **speed-up de 4.55×** frente a 1 núcleo paralelo (**5.01×** frente al secuencial, bajando a **290.0 ms**).
3. Como trabajo futuro, combinar micro-bloques con planificación dinámica, vectorización SIMD (`Vector256<byte>`) y paralelismo sobre múltiples semillas Monte-Carlo permitirá construir intervalos de confianza estadísticos a gran escala.
