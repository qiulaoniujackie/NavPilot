using System;
using NavPilot;

internal static class AstroMathTests
{
    private static int _failures;

    private static void Check(string name, double actual, double expected, double tolerance)
    {
        double delta = Math.Abs(actual - expected);
        bool ok = delta <= tolerance;
        if (!ok) { _failures++; }
        Console.WriteLine("{0} {1}: actual={2:0.000}, expected={3:0.000}, delta={4:0.000}",
            ok ? "PASS" : "FAIL", name, actual, expected, delta);
    }

    private static void CheckText(string name, string actual, string expected)
    {
        bool ok = actual == expected;
        if (!ok) { _failures++; }
        Console.WriteLine("{0} {1}: actual='{2}', expected='{3}'", ok ? "PASS" : "FAIL", name, actual, expected);
    }

    private static int Main()
    {
        const double mu = 3.5316e12;   // Kerbin
        const double r1 = 700000.0;    // 100 km circular
        const double r2 = 800000.0;    // 200 km circular
        double a = AstroMath.HohmannTransferSma(r1, r2);

        Check("sma", a, 750000.0, 1e-6);
        Check("circular speed 100 km", AstroMath.CircularSpeed(mu, r1), 2246.139, 0.5);
        Check("transfer periapsis speed", AstroMath.TransferSpeedAtRadius(mu, r1, a), 2319.803, 0.5);
        Check("transfer apoapsis speed", AstroMath.TransferSpeedAtRadius(mu, r2, a), 2029.827, 0.5);
        Check("circular speed 200 km", AstroMath.CircularSpeed(mu, r2), 2101.071, 0.5);
        Check("transfer time", AstroMath.HohmannTransferTime(mu, r1, r2), 1085.79, 2.0);

        CheckText("format seconds", AstroMath.FormatDuration(3725.0), "1:02:05");
        CheckText("format minutes", AstroMath.FormatDuration(1085.79), "18:06");
        CheckText("format negative", AstroMath.FormatDuration(-5.0), "0:00");

        Console.WriteLine(_failures == 0 ? "ALL TESTS PASSED" : _failures + " TEST(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }
}
