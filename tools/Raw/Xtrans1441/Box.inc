            // Each homogeneity value is in [0,9]. Horizontal sums fit in
            // [0,45] and the complete 5x5 sum fits in [0,225]. Both Lab
            // and derivative scratch arrays are dead by this point.
            const int y0 = MIN(top, 8), x0 = MIN(left, 8);
            const int y1 = mrow - 8, x1 = mcol - 8;
            auto horizontal = reinterpret_cast<unsigned char (*)[LIBRAW_AHD_TILE]>(lab);
            auto totals = reinterpret_cast<unsigned char (*)[LIBRAW_AHD_TILE][LIBRAW_AHD_TILE]>(drv);
            for (int d = 0; d < ndir; ++d)
            {
                for (int y = y0 - 2; y < y1 + 2; ++y)
                    for (int x = x0; x < x1; ++x)
                    {
                        const char *p = &homo[d][y][x];
                        horizontal[y][x] = p[-2] + p[-1] + p[0] + p[1] + p[2];
                    }
                for (int y = y0; y < y1; ++y)
                    for (int x = x0; x < x1; ++x)
                        totals[d][y][x] = horizontal[y-2][x] + horizontal[y-1][x]
                            + horizontal[y][x] + horizontal[y+1][x] + horizontal[y+2][x];
            }
            for (int row = y0; row < y1; ++row)
                for (int col = x0; col < x1; ++col)
                {
                    int hm[8];
                    for (int d = 0; d < ndir; ++d)
                        hm[d] = totals[d][row][col];
