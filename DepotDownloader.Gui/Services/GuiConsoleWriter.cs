// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.IO;
using System.Text;

namespace DepotDownloader.Gui.Services
{
    internal sealed class GuiConsoleWriter : TextWriter
    {
        private readonly Action<string> onLine;
        private readonly StringBuilder buffer = new();
        private readonly object syncLock = new();

        public GuiConsoleWriter(Action<string> onLine)
        {
            this.onLine = onLine;
        }

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            if (value == '\r')
            {
                return;
            }

            string completedLine = null;
            lock (syncLock)
            {
                if (value == '\n')
                {
                    completedLine = buffer.ToString();
                    buffer.Clear();
                }
                else
                {
                    buffer.Append(value);
                }
            }

            if (completedLine != null)
            {
                onLine(completedLine);
            }
        }

        public override void Write(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            foreach (var ch in value)
            {
                Write(ch);
            }
        }

        public override void WriteLine(string value)
        {
            Write(value);
            Write('\n');
        }

        public override void WriteLine()
        {
            Write('\n');
        }

        public override void Flush()
        {
            string remaining = null;
            lock (syncLock)
            {
                if (buffer.Length > 0)
                {
                    remaining = buffer.ToString();
                    buffer.Clear();
                }
            }

            if (!string.IsNullOrEmpty(remaining))
            {
                onLine(remaining);
            }
        }
    }
}
