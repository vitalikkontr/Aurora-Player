// DownmixTables.cs — единственный источник матрицы даунмикса ITU-R BS.775.
// Используется в ChannelMixerProvider и SurroundProvider.
using System;

namespace AuroraPlayer
{
    internal static class DownmixTables
    {
        // Порядок ролей: FL FR FC LFE BL BR SL SR
        // Значения: -3 dB для центра/сурраунда (sqrt(0.5) ≈ 0.707)
        public static readonly float[] L = { 1.0f, 0.0f, 0.707f, 0.0f, 0.707f, 0.0f,   0.707f, 0.0f   };
        public static readonly float[] R = { 0.0f, 1.0f, 0.707f, 0.0f, 0.0f,   0.707f, 0.0f,   0.707f };

        // Роли каналов: 0=FL 1=FR 2=FC 3=LFE 4=BL 5=BR 6=SL 7=SR, -1 = BC (задний центр).
        // Раскладка зависит от числа каналов (порядок как в WAVEFORMATEXTENSIBLE).
        private static readonly int[][] Layouts =
        {
            /* 0 */ Array.Empty<int>(),
            /* 1 */ Array.Empty<int>(),
            /* 2 */ Array.Empty<int>(),
            /* 3 */ new[] { 0, 1, 2 },                        // FL FR FC
            /* 4 */ new[] { 0, 1, 4, 5 },                     // FL FR BL BR (квадро)
            /* 5 */ new[] { 0, 1, 2, 4, 5 },                  // FL FR FC BL BR
            /* 6 */ new[] { 0, 1, 2, 3, 4, 5 },               // 5.1
            /* 7 */ new[] { 0, 1, 2, 3, -1, 6, 7 },           // 6.1: FL FR FC LFE BC SL SR
            /* 8 */ new[] { 0, 1, 2, 3, 4, 5, 6, 7 },         // 7.1
        };

        /// <summary>
        /// Собирает векторы коэффициентов L/R под конкретное число каналов (>2).
        /// Нормализация по сумме коэффициентов, чтобы худший случай не превышал 0 dBFS.
        /// LFE добавляется в оба канала с весом lfe (тоже нормализуется: 100% = уровень фронтальных каналов).
        /// </summary>
        public static void BuildMatrix(int inCh, float lfe, out float[] l, out float[] r)
        {
            l = new float[inCh];
            r = new float[inCh];

            int[] layout = inCh < Layouts.Length
                ? Layouts[inCh]
                : Layouts[8]; // >8 каналов: первые 8 как 7.1, остальные игнорируем

            float sumL = 0f;
            for (int ch = 0; ch < inCh && ch < layout.Length; ch++)
            {
                int role = layout[ch];
                if (role == 3)
                {
                    l[ch] = lfe;
                    r[ch] = lfe;
                }
                else if (role == -1)
                {
                    l[ch] = 0.5f;
                    r[ch] = 0.5f;
                    sumL += 0.5f;
                }
                else
                {
                    l[ch] = L[role];
                    r[ch] = R[role];
                    sumL += l[ch];
                }
            }

            float norm = sumL > 0f ? 1f / sumL : 1f;
            for (int ch = 0; ch < inCh; ch++)
            {
                l[ch] *= norm;
                r[ch] *= norm;
            }
        }
    }
}
