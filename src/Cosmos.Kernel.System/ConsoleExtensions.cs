// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Drawing;
using Cosmos.Kernel.System.Sessions;

namespace Cosmos.Kernel.System
{
    /// <summary>
    /// Provides an extension directly to <see cref="Console"/>.
    /// </summary>
    public static partial class ConsoleExtensions
    {
        extension(Console)
        {
            /// <summary>
            /// Gets the background color of the console as <see cref="Color"/>.
            /// </summary>
            /// <returns>The background color.</returns>
            public static Color GetBackgroundColor()
            {
                return SessionManager.RequireCurrent().Screen.BackgroundColor;
            }

            /// <summary>
            /// Gets the foreground color of the console as <see cref="Color"/>.
            /// </summary>
            /// <returns>The foreground color.</returns>
            public static Color GetForegroundColor()
            {
                return SessionManager.RequireCurrent().Screen.ForegroundColor;
            }

            /// <summary>
            /// Sets the background color of the console as <see cref="Color"/>.
            /// </summary>
            /// <param name="color">The color to set to.</param>
            public static void SetBackgroundColor(Color color)
            {
                ConsoleSession session = SessionManager.RequireCurrent();
                ConsoleColor colorToSet = ConsoleColor.Custom;

                int index = s_palette.IndexOf((uint)color.ToArgb());
                if (index >= 0)
                {
                    colorToSet = (ConsoleColor)index;
                }

                session.BackgroundColor = colorToSet;
                session.Screen.BackgroundColor = color;
            }

            /// <summary>
            /// Sets the foreground color of the console as <see cref="Color"/>.
            /// </summary>
            /// <param name="color">The color to set to.</param>
            public static void SetForegroundColor(Color color)
            {
                ConsoleSession session = SessionManager.RequireCurrent();
                ConsoleColor colorToSet = ConsoleColor.Custom;

                int index = s_palette.IndexOf((uint)color.ToArgb());
                if (index >= 0)
                {
                    colorToSet = (ConsoleColor)index;
                }

                session.ForegroundColor = colorToSet;
                session.Screen.ForegroundColor = color;
            }
        }
    }
}
