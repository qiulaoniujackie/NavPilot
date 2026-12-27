using System;

namespace NavPilot
{
    /// <summary>
    /// Pure orbital-mechanics helpers. No KSP types in here, so this file can be
    /// compiled and tested outside the game.
    /// </summary>
    public static class AstroMath
    {
        public const double StandardGravity = 9.80665;

        public static double CircularSpeed(double mu, double radius)
        {
            return Math.Sqrt(mu / radius);
        }

        public static double TransferSpeedAtRadius(double mu, double radius, double sma)
        {
            return Math.Sqrt(mu * (2.0 / radius - 1.0 / sma));
        }

        public static double HohmannTransferSma(double r1, double r2)
        {
            return 0.5 * (r1 + r2);
        }

        public static double HohmannTransferTime(double mu, double r1, double r2)
        {
            double a = HohmannTransferSma(r1, r2);
            return Math.PI * Math.Sqrt(a * a * a / mu);
        }

        /// <summary>
        /// Formats a number of seconds as a compact countdown/duration.
        /// </summary>
        public static string FormatDuration(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds))
            {
                return "n/a";
            }
            if (seconds < 0.0)
            {
                seconds = 0.0;
            }

            long total = (long)Math.Round(seconds);
            long days = total / 86400L;
            total %= 86400L;
            int hours = (int)(total / 3600L);
            total %= 3600L;
            int minutes = (int)(total / 60L);
            int secs = (int)(total % 60L);

            if (days > 0)
            {
                return string.Format("{0}d {1:00}:{2:00}:{3:00}", days, hours, minutes, secs);
            }
            if (hours > 0)
            {
                return string.Format("{0}:{1:00}:{2:00}", hours, minutes, secs);
            }
            return string.Format("{0}:{1:00}", minutes, secs);
        }
    }
}
