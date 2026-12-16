using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Media;
using VideoOS.Platform;
using VideoOS.Platform.UI.Controls;
using NetworkCentral.Core;
using NetworkCentral.Core.Storage;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using PenLineCap = System.Windows.Media.PenLineCap;

namespace NetworkCentral.Plugin
{
    internal static class PluginLog
    {
        public static void Error(string where, Exception ex) => Write(true, where, ex.ToString());

        public static void Info(string where, string text) => Write(false, where, text);

        private static void Write(bool error, string where, string text)
        {
            try
            {
                EnvironmentManager.Instance.Log(error, "NetworkCentral." + where, text);
            }
            catch
            {
                // Logging is best effort; there is nowhere else to report a failure to log.
            }
        }
    }

    internal static class DataFolder
    {
        private static readonly object Gate = new object();
        private static bool _migrated;

        /// <summary>
        /// %ProgramData%\NetworkCentral, where the Event Server keeps its key, link memory, switch order and activity
        /// log. The first time, the files of %ProgramData%\XpUnifi (the product's earlier name) are copied in.
        /// </summary>
        public static string Path
        {
            get
            {
                string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                string folder = System.IO.Path.Combine(programData, ProductInfo.DataFolderName);
                lock (Gate)
                {
                    if (!_migrated)
                    {
                        _migrated = true;
                        try
                        {
                            int copied = FolderMigration.CopyOnce(System.IO.Path.Combine(programData, ProductInfo.LegacyFolderName), folder);
                            if (copied > 0) PluginLog.Info(nameof(DataFolder), "Copied " + copied + " file(s) from %ProgramData%\\" + ProductInfo.LegacyFolderName + ".");
                        }
                        catch (Exception ex)
                        {
                            PluginLog.Error(nameof(DataFolder), ex);
                        }
                    }
                }

                Directory.CreateDirectory(folder);
                return folder;
            }
        }
    }

    internal static class PluginIcons
    {
        /// <summary>A small switch with three ports, drawn so no image files have to ship.</summary>
        public static Image Network(int size)
        {
            var bitmap = new Bitmap(size, size);
            float s = size / 24f;
            using (var g = Graphics.FromImage(bitmap))
            using (var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(77, 163, 255), Math.Max(1f, 1.6f * s)) { LineJoin = LineJoin.Round })
            using (var fill = new SolidBrush(System.Drawing.Color.FromArgb(77, 163, 255)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);
                g.DrawRectangle(pen, 2.5f * s, 7.5f * s, 19 * s, 9 * s);
                for (int i = 0; i < 3; i++)
                {
                    g.FillRectangle(fill, (5.5f + i * 5) * s, 10.5f * s, 3 * s, 3 * s);
                }
            }

            return bitmap;
        }

        /// <summary>The power symbol, as a filled shape so XProtect can color it for its theme.</summary>
        public static VideoOSIconSourceBase PowerSource()
        {
            Geometry stroke = Geometry.Parse("M12,3 L12,11 M7.05,6.05 A7,7 0 1 0 16.95,6.05");
            Geometry filled = stroke.GetWidenedPathGeometry(new Pen(Brushes.Black, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
            filled.Freeze();
            return new VideoOSIconPathSource
            {
                Path = new System.Windows.Shapes.Path { Data = filled, Fill = Brushes.White, Width = 24, Height = 24, Stretch = Stretch.None },
                AutoColor = true,
            };
        }
    }
}
