// MainWindow.FfmpegStream.cs — потоковый декодер через ffmpeg pipe
#nullable enable

using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace AuroraPlayer
{
    internal enum FfmpegInputHint { Auto, Ape, Wavpack }
}

#nullable restore
