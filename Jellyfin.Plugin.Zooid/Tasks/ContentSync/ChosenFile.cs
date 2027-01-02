using System;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Tasks.Common;

namespace Jellyfin.Plugin.Zooid.Tasks.ContentSync;

/// <summary>
/// The converted file a row takes in place of its original, and the server that gives it. The row still follows its original.
/// </summary>
/// <param name="Source">The server that gives the file.</param>
/// <param name="ItemId">The file's item there.</param>
/// <param name="ConversionId">The file that server converted for this one, or null for a copy it keeps.</param>
/// <param name="Size">The file's size.</param>
/// <param name="Extension">The file's extension, with its dot.</param>
/// <param name="Made">How it was made.</param>
internal sealed record ChosenFile(ScanSource Source, Guid ItemId, string? ConversionId, long Size, string Extension, ConversionRecord Made);
