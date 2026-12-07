# Simulación Monte-Carlo Paralela de Epidemias (Modelo SIRD en Grilla 2-D)

**Entorno:** C# / .NET 10 (x64, Release) · **Hardware:** AMD Ryzen 5 7645HX (6 núcleos físicos / 12 hilos SMT) · **Escala:** $1{,}000 \times 1{,}000$ celdas ($1{,}000{,}000$ personas) × $365$ días ($3.65 \times 10^8$ actualizaciones celda-día).

---

## 1. Introducción y Modelo Matemático

La modelación espacial estocástica de epidemias mediante métodos **Monte-Carlo** permite capturar fenómenos locales —como la formación de frentes de onda, el apantallamiento geográfico y la variabilidad aleatoria de contagios— que los modelos diferenciales agregados asumen homogéneos. Sin embargo, simular poblaciones de un millón de individuos durante un año requiere cientos de millones de evaluaciones de vecindad y muestreos aleatorios, lo que motiva el uso de cómputo paralelo.

### 1.1 Formulación del Modelo SIRD Discreto en Grilla 2-D

El dominio espacial se representa como una malla bidimensional $\Omega = \{0, \dots, N-1\}^2$ con $N = 1{,}000$ ($|\Omega| = 10^6$ individuos). Cada celda $(r, c) \in \Omega$ en el día discreto $t \in \{0, 1, \dots, 365\}$ ocupa exactamente uno de cuatro estados excluyentes:

$$X_{r,c}^{(t)} \in \{\text{S (Susceptible)},\; \text{I (Infectado)},\; \text{R (Recuperado)},\; \text{D (Fallecido)}\}$$

La evolución es **síncrona** (el estado del día $t$ depende únicamente de la configuración completa en $t-1$) bajo **vecindad de Moore** ($\mathcal{N}_8(r,c)$, los 8 vecinos adyacentes con fronteras fijas aisladas). Sea $k_{r,c}^{(t-1)} = \sum_{(i,j)\in\mathcal{N}_8(r,c)} \mathbb{I}\!\left[X_{i,j}^{(t-1)} = \text{I}\right]$ el número de vecinos infectados. Las reglas de transición estocástica son:

1. **Contagio ($\text{S} \to \text{I}$):** Asumiendo contactos diarios independientes con probabilidad elemental $p_{\text{inf}}$ por cada vecino infectado, la probabilidad de no contagiarse es $(1 - p_{\text{inf}})^k$, por lo que:
   $$P\!\left(X_{r,c}^{(t)} = \text{I} \;\middle|\; X_{r,c}^{(t-1)} = \text{S},\; k\right) = 1 - (1 - p_{\text{inf}})^k$$
2. **Resolución de infección ($\text{I} \to \text{R}$ ó $\text{I} \to \text{D}$):** Con eventos diarios mutuamente excluyentes ($p_{\text{rec}} + p_{\text{die}} \le 1$) y una variable uniforme $u \sim \mathcal{U}(0,1)$:
   $$X_{r,c}^{(t)} = \begin{cases} \text{D} & \text{si } u < p_{\text{die}} \\ \text{R} & \text{si } p_{\text{die}} \le u < p_{\text{die}} + p_{\text{rec}} \\ \text{I} & \text{en otro caso} \end{cases}$$
3. **Estados absorbentes:** $\text{R}$ y $\text{D}$ permanecen invariantes, garantizando la conservación estricta $S(t) + I(t) + R(t) + D(t) = N^2$ en todo día $t$.

### 1.2 Estadísticas Globales y Número Reproductivo ($R_0$ y $R_t$)

Al cierre de cada día se calculan los conteos globales $S(t), I(t), R(t), D(t)$, los nuevos contagios $\Delta I_{\text{nuevos}}(t)$, los **infectados acumulados** $I_{\text{acum}}(t) = I(0) + \sum_{\tau=1}^t \Delta I_{\text{nuevos}}(\tau)$ y el **número reproductivo efectivo diario**:

$$R_t = \frac{\Delta I_{\text{nuevos}}(t)}{I(t-1)\cdot(p_{\text{rec}} + p_{\text{die}})}$$

El denominador representa las salidas esperadas del compartimento infectado en el día $t$, de modo que $R_t > 1$ indica expansión del brote y $R_t = 1$ coincide con el pico epidémico. El **$R_0$ empírico inicial** se estima ponderando $\Delta I_{\text{nuevos}}(t)$ sobre los primeros 25 días activos (cuando $S/N \ge 0.90$), y se contrasta con el límite teórico de mezcla homogénea $R_{0,\text{campo medio}} = \frac{8 p_{\text{inf}}}{p_{\text{rec}} + p_{\text{die}}}$.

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

La implementación de referencia (`secuencial/SirdSequential.cs`) emplea un esquema de **doble búfer** (`current` y `next`) con relleno perimetral de 1 celda (`(N+2) × (N+2)`), eliminando comprobaciones de frontera en el bucle interno, y una tabla precalculada de 9 entradas para $1-(1-p_{\text{inf}})^k$. Antes de ejecutar la escala completa, la suite `ValidationTests.cs` verificó **7 invariantes en grillas pequeñas ($11\times 11$, $15\times 15$ y $20\times 20$)**:
1. Conservación exacta $S+I+R+D = 400$ durante 60 días (`PASS`).
2. Cero contagios nuevos con $p_{\text{inf}} = 0$ (`PASS`).
3. Propagación determinista con $p_{\text{inf}} = 1, p_{\text{rec}} = p_{\text{die}} = 0$ en $11\times 11$: frente exacto de Chebyshev $(2t+1)^2 \implies 1, 9, 25, 49, 81, 121$ infectados (`PASS`).
4. Recuperación total en 1 día con $p_{\text{rec}} = 1$ (`PASS`).
5. Mortalidad total en 1 día con $p_{\text{die}} = 1$ (`PASS`).
6. Monotonicidad de estados ($S$ no creciente; $R, D, I_{\text{acum}}$ no decrecientes) (`PASS`).
7. Reproducibilidad bit-a-bit con la misma semilla (`PASS`).

### 2.2 Descomposición 2-D en Bloques y *Ghost-Cells*

El motor paralelo (`paralelo/SirdParallel.cs`) particiona el dominio en una malla equilibrada de $P_r \times P_c$ bloques para minimizar la relación perímetro/área: $1\times 1$ ($P=1$), $2\times 1$ ($P=2$), $2\times 2$ ($P=4$) y $4\times 2$ ($P=8$). Cada bloque asignado a un hilo trabajador persistente posee su **propia memoria local contigua** con un halo explícito de 1 celda de ancho (`(localRows + 2) × (localCols + 2)`), logrando que en $P=8$ cada bloque ocupe solo $\approx 126\text{ KB}$ (ajustándose completamente en la caché L2 privada de cada núcleo).

El ciclo diario de cada hilo consta de tres fases libres de condiciones de carrera:
1. **Intercambio de *Ghost-Cells* (Halo Exchange):** Cada bloque copia en su halo las filas fronterizas Norte/Sur (vía `Buffer.BlockCopy`), las columnas Oeste/Este y las 4 esquinas diagonales (requeridas por la vecindad de Moore) leyendo el interior inmutable de `Current` de sus bloques vecinos.
2. **Actualización local y PRNG determinista:** Cada celda $(r,c)$ del día $t$ obtiene su muestra uniforme mediante un PRNG basado en contador sin estado (`SplitMix64(seed, day, r, c)`). Esto elimina toda contención entre hilos y garantiza **equivalencia matemática bit-a-bit** entre la corrida secuencial y cualquier descomposición paralela ($P = 1, 2, 4, 8$).
3. **Sincronización, intercambio de búferes y Reducción Paralela en Árbol Binario:** Tras una barrera liviana *sense-reversing* (`FastBarrier` con `SpinWait.SpinOnce(-1)` para evitar el tick de $15.6\text{ ms}$ de `Thread.Sleep(1)` en Windows), cada bloque intercambia sus referencias `Current <-> Next` en $O(1)$ y ejecuta `ParallelReducer.TreeReduce` en $\lceil \log_2 P \rceil$ etapas sobre acumuladores alineados a **128 bytes** (`[StructLayout(LayoutKind.Explicit, Size = 128)]`) para suprimir *false sharing*.

---

## 3. Análisis Experimental de *Strong Scaling*

Se evaluó el *strong scaling* manteniendo fijo el tamaño del problema ($1{,}000 \times 1{,}000$, 365 días) variando $P \in \{1, 2, 4, 8\}$ núcleos. Tras un *warm-up* del compilador JIT de .NET 10, se ejecutaron 3 repeticiones por configuración tomando la mediana. En todas las configuraciones paralelas se verificó **`0` celdas distintas** respecto a la grilla secuencial final y concordancia exacta de los 365 días de estadísticas globales.

| Modo | Núcleos ($P$) | Bloques | Mediana (ms) | Cómputo (ms) | Ghost-cells (ms) | Sync+Red. (ms) | Speed-up ($T_1/T_p$) | Speed-up ($T_{\text{seq}}/T_p$) | Eficiencia | Diff |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Secuencial | 1 | `1×1` | 1,181.21 | 1,181.21 | 0.00 | 0.00 | 1.08× | 1.00× | 100.0% | 0 |
| Paralelo | 1 | `1×1` | 1,276.77 | 1,276.66 | 0.03 | 0.03 | **1.00×** | 0.93× | 100.0% | 0 |
| Paralelo | 2 | `2×1` | 877.00 | 862.45 | 0.06 | 14.31 | **1.46×** | 1.35× | 72.8% | 0 |
| Paralelo | 4 | `2×2` | 551.68 | 471.83 | 0.77 | 82.13 | **2.31×** | 2.14× | 57.9% | 0 |
| Paralelo | 8 | `4×2` | **298.89** | 255.42 | 0.54 | 39.96 | **4.27×** | **3.95×** | 53.4% | 0 |

![Gráfica Strong Scaling](../resultados/grafica_speedup.png)

### Interpretación de Resultados y Ley de Amdahl

1. **Overhead mínimo de *ghost-cells*:** El intercambio de halos consume entre **0.03 ms y 0.77 ms** en todo el año ($<0.2\%$ del tiempo total), confirmando que la partición 2-D minimiza la comunicación de bordes y aprovecha la localidad de caché.
2. **Desbalanceo de carga espacial (*load imbalance*):** En la tabla destaca que `Sync+Red.` es mayor en 4 núcleos (`82.1 ms`) que en 8 núcleos (`40.0 ms`). Esto ocurre porque las celdas susceptibles sin vecinos infectados y las celdas $R/D$ no invocan `FastRng`, haciendo que los bloques con frentes de onda activos tarden más que los bloques inactivos; los hilos rápidos esperan en la barrera diaria. Al subdividir en 8 bloques más pequeños (`4×2`), el frente epidémico se reparte más equitativamente y cada bloque cabe en caché L2, reduciendo la espera en barrera a la mitad.
3. **Ajuste con la Ley de Amdahl y límites de hardware:** Con $S(8) = 4.27\times$, la fracción paralelizable efectiva estimada es $f \approx 87.5\%$ ($s_{\text{ef}} \approx 12.5\%$). Además del desbalanceo espacial, el procesador **AMD Ryzen 5 7645HX** posee **6 núcleos físicos** (12 hilos SMT): escalar de 4 a 8 hilos cruza la frontera física de 6 núcleos hacia hilos lógicos SMT que comparten unidades de ejecución y reducen la frecuencia turbo sostenida. Aun así, el tiempo total cae de $1.28\text{ s}$ a **$0.30\text{ s}$** (**4.27×** frente a 1 núcleo paralelo y **3.95×** frente al código secuencial puro).

---

## 4. Dinámica Epidemiológica, Visualización y Conclusiones

### 4.1 Evolución del Brote SIRD y Análisis de $R_0$

Los 12 focos iniciales ($108$ personas) generan ondas circulares que se expanden durante los primeros 150 días, colisionan entre los días 180 y 260 provocando el pico máximo de infección, y finalmente decaen al agotarse la población susceptible local.

| Día | Susceptibles ($S$) | Infectados ($I$) | Recuperados ($R$) | Fallecidos ($D$) | Acumulados ($I_{\text{acum}}$) | $R_t$ diario |
| :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| 0 | 999,892 | 108 | 0 | 0 | 108 | — |
| 60 | 966,413 | 10,743 | 21,484 | 1,360 | 33,587 | 1.34 |
| 150 | 783,066 | 32,098 | 173,778 | 11,058 | 216,934 | 1.08 |
| **235 (Pico)** | **475,411** | **46,752** | **449,682** | **28,155** | **524,589** | **1.004** |
| 365 (Final) | 124,706 | 18,586 | 806,240 | 50,468 | 875,294 (87.5%) | 0.86 |

![Curvas SIRD y Rt](../resultados/grafica_curvas_sird.png)

Dos observaciones validan el rigor físico del simulador:
- **Apantallamiento espacial de $R_0$:** Mientras el modelo teórico de mezcla perfecta predice $R_{0,\text{campo medio}} = \frac{8 \times 0.12}{0.085} = 11.29$, el **$R_0$ empírico inicial** en la grilla 2-D resulta **$2.18$**, y $R_t$ cruza exactamente $1.004$ en el día del pico (día 235). Esto se debe al agrupamiento espacial: la mayoría de los vecinos de una celda infectada detrás del frente ya están infectados o recuperados, restringiendo el contagio al anillo perimetral.
- **Convergencia Monte-Carlo de la letalidad:** Al día 365 la letalidad observada sobre casos cerrados es $\frac{50{,}468}{806{,}240 + 50{,}468} = 5.891\%$, desviándose solo **$0.009$ puntos porcentuales** de la esperanza teórica exacta $5.882\%$.

### 4.2 Verificación Visual *Side-by-Side*

La animación entregada (`resultados/brote_side_by_side.gif`, 123 fotogramas, 1.63 MB) compara lado a lado la grilla secuencial (izquierda) y la paralela de 8 núcleos con líneas punteadas de la partición `4×2` (derecha). Como se aprecia en el fotograma del día 228, los frentes rojos de infección cruzan las fronteras entre bloques sin distorsión ni discontinuidad, manteniendo `DIFF = 0 CELDAS` en todos los fotogramas.

![Comparación side-by-side día 228](../resultados/preview_side_by_side_pico.png)

### 4.3 Conclusiones

1. Se implementó y validó un simulador Monte-Carlo SIRD de $10^6$ personas en C# (.NET 10) con separación limpia entre código secuencial y paralelo, logrando equivalencia bit-a-bit verificada en todas las pruebas.
2. La combinación de descomposición 2-D en bloques, búferes locales con *ghost-cells*, PRNG determinista por coordenada (`SplitMix64`), barrera *sense-reversing* y reducción paralela en árbol binario alcanzó un **speed-up de 4.27× en 8 núcleos** (298.9 ms frente a 1,276.8 ms), con un costo de intercambio de halos inferior al $0.2\%$.
3. Como mejora futura, una descomposición en mayor número de sub-bloques con balanceo dinámico (*work-stealing*) mitigaría el desbalanceo espacial de frentes activos y elevaría aún más la eficiencia en arquitecturas de muchos núcleos.
