namespace TradeSmartOnline.Sdk.Greeks;

/// <summary>
/// The standard normal distribution for the option models. .NET has no <c>erfc</c>: <see cref="Erfc"/> is a port of
/// the FreeBSD msun <c>s_erf.c</c> routine (the one libm and Python's <c>math.erfc</c> use, also ported by the Java and
/// JavaScript SDKs), so the normal CDF agrees with the Python SDK to about 1e-15.
/// </summary>
internal static class NormalLaw
{
    private const double Erx = 8.45062911510467529297e-1;
    private const double Pp0 = 1.28379167095512558561e-1;
    private const double Pp1 = -3.2504210724700149937e-1;
    private const double Pp2 = -2.84817495755985104766e-2;
    private const double Pp3 = -5.77027029648944159157e-3;
    private const double Pp4 = -2.3763016656650163e-5;
    private const double Qq1 = 3.97917223959155352819e-1;
    private const double Qq2 = 6.50222499887672944485e-2;
    private const double Qq3 = 5.08130628187576562776e-3;
    private const double Qq4 = 1.3249473800432164e-4;
    private const double Qq5 = -3.9602282787753681232e-6;
    private const double Pa0 = -2.36211856075265944077e-3;
    private const double Pa1 = 4.14856118683748331666e-1;
    private const double Pa2 = -3.72207876035701323847e-1;
    private const double Pa3 = 3.18346619901161753674e-1;
    private const double Pa4 = -1.10894694282396677476e-1;
    private const double Pa5 = 3.54783043256182359371e-2;
    private const double Pa6 = -2.166375594868790843e-3;
    private const double Qa1 = 1.06420880400844228286e-1;
    private const double Qa2 = 5.40397917702171048937e-1;
    private const double Qa3 = 7.18286544141962662868e-2;
    private const double Qa4 = 1.26171219808761642112e-1;
    private const double Qa5 = 1.36370839120290507362e-2;
    private const double Qa6 = 1.1984499846799107417e-2;
    private const double Ra0 = -9.86494403484714822705e-3;
    private const double Ra1 = -6.93858572707181764372e-1;
    private const double Ra2 = -1.05586262253232909814e1;
    private const double Ra3 = -6.23753324503260060396e1;
    private const double Ra4 = -1.62396669462573470355e2;
    private const double Ra5 = -1.84605092906711035994e2;
    private const double Ra6 = -8.12874355063065934246e1;
    private const double Ra7 = -9.81432934416914548592;
    private const double Sa1 = 1.96512716674392571292e1;
    private const double Sa2 = 1.376577541435190426e2;
    private const double Sa3 = 4.34565877475229228821e2;
    private const double Sa4 = 6.45387271733267880336e2;
    private const double Sa5 = 4.29008140027567833386e2;
    private const double Sa6 = 1.08635005541779435134e2;
    private const double Sa7 = 6.57024977031928170135;
    private const double Sa8 = -6.04244152148580987438e-2;
    private const double Rb0 = -9.86494292470009928597e-3;
    private const double Rb1 = -7.99283237680523006574e-1;
    private const double Rb2 = -1.77579549177547519889e1;
    private const double Rb3 = -1.60636384855821916062e2;
    private const double Rb4 = -6.37566443368389627722e2;
    private const double Rb5 = -1.02509513161107724954e3;
    private const double Rb6 = -4.83519191608651397019e2;
    private const double Sb1 = 3.03380607434824582924e1;
    private const double Sb2 = 3.25792512996573918826e2;
    private const double Sb3 = 1.53672958608443695994e3;
    private const double Sb4 = 3.19985821950859553908e3;
    private const double Sb5 = 2.55305040643316442583e3;
    private const double Sb6 = 4.74528541206955367215e2;
    private const double Sb7 = -2.24409524465858183362e1;

    private static readonly double Sqrt2 = Math.Sqrt(2.0);
    private static readonly double Sqrt2Pi = Math.Sqrt(2.0 * Math.PI);

    /// <summary>The standard normal CDF, <c>0.5 · erfc(−x / √2)</c>.</summary>
    public static double Cdf(double x) => 0.5 * Erfc(-x / Sqrt2);

    /// <summary>The standard normal density.</summary>
    public static double Pdf(double x) => Math.Exp(-x * x / 2.0) / Sqrt2Pi;

    /// <summary>The complementary error function (msun <c>erfc</c>).</summary>
    public static double Erfc(double x)
    {
        if (double.IsNaN(x))
        {
            return double.NaN;
        }

        long bits = BitConverter.DoubleToInt64Bits(x);
        int ix = (int)(bits >>> 32) & 0x7fffffff;
        bool negative = bits < 0;
        if (ix >= 0x7ff00000)
        {
            return negative ? 2.0 : 0.0;
        }

        if (ix < 0x3feb0000)
        {
            // |x| < 0.84375
            if (ix < 0x3c700000)
            {
                return 1.0 - x;
            }

            double z = x * x;
            double r = Pp0 + (z * (Pp1 + (z * (Pp2 + (z * (Pp3 + (z * Pp4)))))));
            double s = 1.0 + (z * (Qq1 + (z * (Qq2 + (z * (Qq3 + (z * (Qq4 + (z * Qq5)))))))));
            double y = r / s;
            return negative || ix < 0x3fd00000 ? 1.0 - (x + (x * y)) : 0.5 - ((x * y) + (x - 0.5));
        }

        if (ix < 0x3ff40000)
        {
            // 0.84375 <= |x| < 1.25
            double s = Math.Abs(x) - 1.0;
            double p = Pa0 + (s * (Pa1 + (s * (Pa2 + (s * (Pa3 + (s * (Pa4 + (s * (Pa5 + (s * Pa6)))))))))));
            double q = 1.0 + (s * (Qa1 + (s * (Qa2 + (s * (Qa3 + (s * (Qa4 + (s * (Qa5 + (s * Qa6)))))))))));
            return negative ? 1.0 + (Erx + (p / q)) : 1.0 - Erx - (p / q);
        }

        if (ix < 0x403c0000)
        {
            // 1.25 <= |x| < 28
            double ax = Math.Abs(x);
            double s = 1.0 / (ax * ax);
            double r;
            double t;
            if (ix < 0x4006db6d)
            {
                r = Ra0 + (s * (Ra1 + (s * (Ra2 + (s * (Ra3 + (s * (Ra4 + (s * (Ra5 + (s * (Ra6 + (s * Ra7)))))))))))));
                t = 1.0 + (s * (Sa1 + (s * (Sa2 + (s * (Sa3 + (s * (Sa4 + (s * (Sa5 + (s * (Sa6 + (s * (Sa7 + (s * Sa8)))))))))))))));
            }
            else
            {
                if (negative && ix >= 0x40180000)
                {
                    return 2.0;
                }

                r = Rb0 + (s * (Rb1 + (s * (Rb2 + (s * (Rb3 + (s * (Rb4 + (s * (Rb5 + (s * Rb6)))))))))));
                t = 1.0 + (s * (Sb1 + (s * (Sb2 + (s * (Sb3 + (s * (Sb4 + (s * (Sb5 + (s * (Sb6 + (s * Sb7)))))))))))));
            }

            double z = ClearLowWord(ax);
            double e = Math.Exp((-z * z) - 0.5625) * Math.Exp(((z - ax) * (z + ax)) + (r / t));
            return negative ? 2.0 - (e / ax) : e / ax;
        }

        return negative ? 2.0 : 0.0;
    }

    /// <summary><paramref name="x"/> with the low 32 bits of its mantissa cleared.</summary>
    private static double ClearLowWord(double x) =>
        BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) & unchecked((long)0xffffffff00000000UL));
}
