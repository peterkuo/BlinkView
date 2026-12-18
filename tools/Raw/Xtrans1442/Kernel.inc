            // Keep one row of thresholds. SIMD lanes are adjacent columns,
            // so all nine neighbours come from contiguous rows of one map.
            alignas(16) float rowThreshold[LIBRAW_AHD_TILE];
            for (int row = 4; row < mrow - 4; ++row)
            {
                for (int x = 4; x < mcol - 4; ++x)
                    rowThreshold[x] = FLT_MAX;
                for (int d = 0; d < ndir; ++d)
                {
                    const float *center = drv[d][row];
#pragma clang loop vectorize_width(4)
                    for (int x = 4; x < mcol - 4; ++x)
                        if (rowThreshold[x] > center[x]) rowThreshold[x] = center[x];
                }
                for (int x = 4; x < mcol - 4; ++x)
                    rowThreshold[x] *= 8;
                for (int d = 0; d < ndir; ++d)
                {
                    const float *above = drv[d][row - 1];
                    const float *middle = drv[d][row];
                    const float *below = drv[d][row + 1];
                    char *dst = homo[d][row];
#pragma clang loop vectorize_width(4)
                    for (int x = 4; x < mcol - 4; ++x)
                    {
                        const float t = rowThreshold[x];
                        dst[x] = (above[x-1] <= t) + (above[x] <= t) + (above[x+1] <= t)
                               + (middle[x-1] <= t) + (middle[x] <= t) + (middle[x+1] <= t)
                               + (below[x-1] <= t) + (below[x] <= t) + (below[x+1] <= t);
                    }
                }
            }
