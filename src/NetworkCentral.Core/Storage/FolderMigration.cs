using System;
using System.Globalization;
using System.IO;

namespace NetworkCentral.Core.Storage
{
    /// <summary>
    /// Carries data over from the folders the product used before it was Network Central (XpUnifi): the Event
    /// Server's key (without it, saved API keys could not be read), link memory, switch order and activity history,
    /// and each user's column widths.
    /// </summary>
    public static class FolderMigration
    {
        /// <summary>
        /// Copies the files of <paramref name="oldFolder"/> into <paramref name="newFolder"/> once. A file already in
        /// the new folder is never overwritten, and the old folder is left as it is, so going back to the old version
        /// still works. Returns how many files were copied (0 when there was nothing to do).
        /// </summary>
        public static int CopyOnce(string oldFolder, string newFolder)
        {
            if (!Directory.Exists(oldFolder)) return 0;
            string marker = Path.Combine(newFolder, "copied-from-" + Path.GetFileName(oldFolder.TrimEnd('\\', '/')) + ".txt");
            if (File.Exists(marker)) return 0;

            Directory.CreateDirectory(newFolder);
            int copied = 0;
            foreach (string file in Directory.GetFiles(oldFolder))
            {
                string target = Path.Combine(newFolder, Path.GetFileName(file));
                if (File.Exists(target)) continue;
                File.Copy(file, target);
                copied++;
            }

            File.WriteAllText(marker, "Files were copied from " + oldFolder + " on "
                + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)
                + ". That folder can be deleted once this version has run for a while.\r\n");
            return copied;
        }
    }
}
