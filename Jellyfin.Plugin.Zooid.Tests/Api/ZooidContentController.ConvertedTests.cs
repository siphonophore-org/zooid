using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>The converted file routes follow every rule of the original's route, and give a file only to the connection that asked for it.</summary>
public sealed partial class ZooidContentControllerTests
{
    private ConversionWorker Converter()
    {
        var (sources, stub) = InterfaceStub.Create<IMediaSourceManager>();
        stub.Answer(nameof(IMediaSourceManager.GetMediaStreams), _ => new List<MediaStream>());
        BaseItem.MediaSourceManager = sources;
        _harness.Config.Configuration.EnableContentSync = true;
        _harness.Config.Configuration.ConvertDownloads = true;
        _harness.Config.Configuration.MinimumFreeDiskSpaceGb = 0;
        return new ConversionWorker(_harness.Config, new FakeConversionRunner(), NullLogger<ConversionWorker>.Instance, TimeProvider.System);
    }

    private static int? StatusOf(IActionResult? result) => (result as IStatusCodeActionResult)?.StatusCode;

    /// <summary>
    /// A connection asks for a converted file until it is ready, reads it with its piece list, and releases it.
    /// True: each step answers as the original's routes do.
    /// False: the download could not be resumed, checked, or cleaned up.
    /// </summary>
    [Fact]
    public async Task Converted_AskReadRelease()
    {
        using var converter = Converter();
        var controller = Controller();
        var first = controller.AskConverted(ItemId, TestProfiles.Compatible, converter).Value!;
        Assert.Equal(ConversionState.Queued, first.State);

        converter.Advance(CancellationToken.None);
        await converter.Running;
        var ready = controller.AskConverted(ItemId, TestProfiles.Compatible, converter).Value!;

        Assert.Equal((ConversionState.Ready, 4L, 1234L, ".mp4"), (ready.State, ready.Size, ready.SourceSize, ready.Extension));
        var file = Assert.IsType<PhysicalFileResult>(controller.ConvertedFile(ItemId, ready.Id!, converter));
        Assert.True(file.EnableRangeProcessing);
        Assert.Equal("made", System.IO.File.ReadAllText(file.FileName));
        Assert.IsType<FileContentResult>(controller.ConvertedPieces(ItemId, ready.Id!, converter));
        Assert.NotEmpty(controller.Response.Headers[ZooidContentController.FileIdHeader].ToString());

        Assert.Equal(204, StatusOf(controller.ReleaseConverted(ItemId, ready.Id!, converter)));
        Assert.Equal(404, StatusOf(controller.ConvertedFile(ItemId, ready.Id!, converter)));
    }

    /// <summary>
    /// An unsigned caller, and one the library is not offered to, ask for a converted file.
    /// True: both are refused as for the original, and nothing is converted.
    /// False: conversion would be a way around every limit on the original.
    /// </summary>
    [Fact]
    public void Converted_NotAllowed_IsRefused()
    {
        using var converter = Converter();
        var unsigned = Controller(null);

        Assert.Equal(403, StatusOf(unsigned.AskConverted(ItemId, TestProfiles.Compatible, converter).Result));
        Assert.Equal(403, StatusOf(unsigned.ConvertedFile(ItemId, "x", converter)));
        Assert.Equal(403, StatusOf(unsigned.ConvertedPieces(ItemId, "x", converter)));
        Assert.Equal(403, StatusOf(unsigned.ReleaseConverted(ItemId, "x", converter)));

        _folderOfItem = OtherLibrary;
        Assert.Equal(404, StatusOf(Controller().AskConverted(ItemId, TestProfiles.Compatible, converter).Result));
        converter.Advance(CancellationToken.None);
        Assert.True(converter.Running.IsCompleted);
    }

    /// <summary>
    /// A format this version does not know is asked for.
    /// True: it answers 400.
    /// False: the wrong format would be made.
    /// </summary>
    [Fact]
    public void Converted_UnknownFormat_Answers400()
    {
        using var converter = Converter();

        Assert.Equal(400, StatusOf(Controller().AskConverted(ItemId, new ConversionWish { VideoCodec = (ConversionVideoCodec)9 }, converter).Result));
    }

    /// <summary>
    /// Converting is off.
    /// True: the answer is to take the original.
    /// False: a server that has not heard of the change would wait for good.
    /// </summary>
    [Fact]
    public void Converted_Off_AnswersOriginal()
    {
        using var converter = Converter();
        _harness.Config.Configuration.ConvertDownloads = false;

        Assert.Equal(ConversionState.Original, Controller().AskConverted(ItemId, TestProfiles.Compatible, converter).Value!.State);
    }
}
