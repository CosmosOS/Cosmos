// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Drawing;
using Cosmos.Kernel.System.Sessions;

namespace Cosmos.Kernel.System;

/// <summary>
/// Provides an extension directly to <see cref="Console"/>: its colors as
/// <see cref="Color"/>, beyond the sixteen of <see cref="ConsoleColor"/>.
/// </summary>
public static class ConsoleExtensions
{
    /// <summary>Reads a shell command with session-local history. Ordinary Console.ReadLine does not retain input.</summary>
    /// <returns>The command, or null when the current session has no more input.</returns>
    public static string? ReadCommandLine()
    {
        return SessionManager.CurrentInput?.ReadLine(commandHistory: true);
    }

    extension(Console)
    {
        /// <summary>
        /// Gets the background color of the console as <see cref="Color"/>.
        /// </summary>
        /// <returns>The background color, by value: compare it through <see cref="Color.ToArgb"/>, since a named color only equals itself.</returns>
        /// <exception cref="InvalidOperationException">There is no console yet.</exception>
        public static Color GetBackgroundColor()
        {
            return SessionManager.RequireCurrent().ExactBackgroundColor;
        }

        /// <summary>
        /// Gets the foreground color of the console as <see cref="Color"/>.
        /// </summary>
        /// <returns>The foreground color, by value: compare it through <see cref="Color.ToArgb"/>, since a named color only equals itself.</returns>
        /// <exception cref="InvalidOperationException">There is no console yet.</exception>
        public static Color GetForegroundColor()
        {
            return SessionManager.RequireCurrent().ExactForegroundColor;
        }

        /// <summary>
        /// Sets the background color of the console as <see cref="Color"/>.
        /// <see cref="Console.BackgroundColor"/> then reads the nearest of
        /// the sixteen console colors.
        /// </summary>
        /// <param name="color">The color to set to. Its alpha doesn't count: it gets forced to 255.</param>
        /// <exception cref="InvalidOperationException">There is no console yet.</exception>
        public static void SetBackgroundColor(Color color)
        {
            color = Color.FromArgb(byte.MaxValue, color.R, color.G, color.B);
            SessionManager.RequireCurrent().ExactBackgroundColor = color;
        }

        /// <summary>
        /// Sets the foreground color of the console as <see cref="Color"/>.
        /// <see cref="Console.ForegroundColor"/> then reads the nearest of
        /// the sixteen console colors.
        /// </summary>
        /// <param name="color">The color to set to. Its alpha counts: text in a color whose alpha is 0, such as <c>Color.FromArgb(0x432515)</c>, is not drawn.</param>
        /// <exception cref="InvalidOperationException">There is no console yet.</exception>
        public static void SetForegroundColor(Color color)
        {
            SessionManager.RequireCurrent().ExactForegroundColor = color;
        }
    }
}
