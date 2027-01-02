using System;
using System.Collections.Generic;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>A file that can be converted, as Jellyfin knows it.</summary>
/// <param name="ItemId">The item the file belongs to.</param>
/// <param name="Path">The file's path.</param>
/// <param name="IsAudio">Whether the file is music or an audiobook.</param>
/// <param name="Streams">The streams inside the file, with the index ffmpeg knows each by.</param>
/// <param name="Size">The file's size in bytes.</param>
/// <param name="RunTime">How long the file plays, or zero when that is not known.</param>
public sealed record ConversionSource(Guid ItemId, string Path, bool IsAudio, IReadOnlyList<MediaStream> Streams, long Size, TimeSpan RunTime);
