// A stand-in ApiClient, LibraryMenu, and Dashboard with a generic pool for the Zooid doc screenshots.
// This server is Living Room. It syncs with Basement, pulls from Cabin, and pushes to Office.
window.__errs = [];
window.addEventListener('error', function (e) { __errs.push(String(e.message)); });
window.addEventListener('unhandledrejection', function (e) { __errs.push('rejection: ' + String(e.reason && e.reason.stack || e.reason)); });
(function () { var ce = console.error; console.error = function () { __errs.push([].join.call(arguments, ' ')); ce.apply(console, arguments); }; })();

// The plugin's strings come from server.py, which serves them as the plugin's Translations route does.
(function () {
    var real = window.fetch;
    window.fetch = function (url, options) {
        var text = String(url);
        var at = text.indexOf('Zooid/Config/Translations');
        return real.call(window, at >= 0 ? '/' + text.slice(at) : url, options);
    };
})();

var VERSION = '12.4.0.0';
var now = Date.now();
function ago(min) { return new Date(now - min * 60000).toISOString(); }
function ahead(min) { return new Date(now + min * 60000).toISOString(); }
function clone(o) { return JSON.parse(JSON.stringify(o)); }
function id(n) { return ('00000000000000000000000000000000' + n.toString(16)).slice(-32); }

// This server's libraries and users.
var LOCAL_LIBRARIES = [
    { ItemId: 'a1000000000000000000000000000001', Name: 'Movies', CollectionType: 'movies', Locations: ['/media/movies'] },
    { ItemId: 'a1000000000000000000000000000002', Name: 'TV Shows', CollectionType: 'tvshows', Locations: ['/media/tv'] },
    { ItemId: 'a1000000000000000000000000000003', Name: 'Kids', CollectionType: 'movies', Locations: ['/media/kids'] },
    { ItemId: 'a1000000000000000000000000000004', Name: 'Music', CollectionType: 'music', Locations: ['/media/music'] }
];
var LOCAL_USERS = [
    { Id: 'c1000000000000000000000000000001', Name: 'alex', Policy: { IsAdministrator: true } },
    { Id: 'c1000000000000000000000000000002', Name: 'jordan', Policy: { IsAdministrator: false } },
    { Id: 'c1000000000000000000000000000003', Name: 'sam', Policy: { IsAdministrator: false } },
    { Id: 'c1000000000000000000000000000004', Name: 'kids', Policy: { IsAdministrator: false } }
];

// Each server's own libraries, as GetSourceLibraries answers.
var SOURCE_LIBRARIES = {
    basement: [
        { Id: 'b2000000000000000000000000000001', Name: 'Movies', Locations: ['/data/movies', '/data/movies-4k'] },
        { Id: 'b2000000000000000000000000000002', Name: 'Shows', Locations: ['/data/shows'] },
        { Id: 'b2000000000000000000000000000003', Name: 'Family Movies', Locations: ['/data/family'] }
    ],
    cabin: [{ Id: 'b3000000000000000000000000000001', Name: 'Movies', Locations: ['/srv/movies'] }],
    office: [{ Id: 'b4000000000000000000000000000001', Name: 'Movies', Locations: ['/mnt/media/movies'] }],
    loft: []
};

// One library mapping from a server's library to a local one.
function libraryMapping(server, source, local, extra) {
    var s = SOURCE_LIBRARIES[server][source], l = LOCAL_LIBRARIES[local];
    return Object.assign({ SourceLibraryId: s.Id, SourceLibraryName: s.Name, SourceRootPath: s.Locations[0], SourceFolders: s.Locations.slice(), ExcludedSourceFolders: null, LocalLibraryId: l.ItemId, LocalLibraryName: l.Name,
        LocalRootPath: l.Locations[0], IsEnabled: true, FilterMode: 'AllowAll', FilteredItems: [], StorageMode: 'Copy', ExcludeFromLinkCache: false, PermanentItems: [],
        SplitRootPaths: [], SplitRule: 'Balanced', VersionRule: 'HighestQuality', VersionsPerTitle: 0 }, extra || {});
}

function server(o) {
    var role = o.Role || 'Server';
    delete o.Role;
    return Object.assign({ AllowPrivateNetwork: true, IsEnabled: true, AllowLinking: false, LinkMaxStreams: 0, LinkTakeMaxStreams: 0,
        LinkHonorBitrateLimit: false, LinkCompatibility: false, LinkStreamSpeedMbps: 0, LinkScheduledStreamSpeedMbps: 0, ReaderRating: 'Medium', PlaysAsUserId: '', OfferedLibraryIds: [],
        SyncContent: true, SyncMetadata: true, SyncPeople: true, AlternativeUrls: [], AddressLock: [], LibraryMappings: [],
        Identity: { ServerId: o.ServerId, SigningPublicKey: 'MFkw', ExchangePublicKey: 'MFkw', InstallMarker: 'm', Role: role, Accepted: true } }, o);
}

// The fingerprint a server ID shows as, such as K7Q2-M4XW-Z5R3.
function fingerprint(serverId) { var u = serverId.toUpperCase(); return u.slice(0, 4) + '-' + u.slice(4, 8) + '-' + u.slice(8, 12); }

var SERVERS = [
    server({ Key: 'e1000000000000000000000000000001', Name: 'Basement', Url: 'http://basement:8096', ServerName: 'Basement', ServerId: 'k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5', Mode: 'Sync',
        AllowLinking: true, LinkCompatibility: true, LinkMaxStreams: 4, ReaderRating: 'High', AlternativeUrls: [{ Url: 'http://10.0.0.20:8096', AllowPrivateNetwork: true }],
        LibraryMappings: [
            libraryMapping('basement', 0, 0, { SplitRootPaths: ['/mnt/disk2/movies'] }),
            libraryMapping('basement', 1, 1, { StorageMode: 'Link',
                PermanentItems: [{ ItemId: '71000000000000000000000000000001', Name: 'The Lighthouse Keepers', Year: 2021, Path: '/data/shows/The Lighthouse Keepers', Type: 'Series' }] }),
            libraryMapping('basement', 2, 2, { FilterMode: 'Blacklist', FilteredItems: [{ ItemId: '72000000000000000000000000000001', Name: 'Midnight Creatures', Year: 2019, Path: '/data/family/Midnight Creatures (2019)', Type: 'Movie' }] })
        ] }),
    server({ Key: 'e1000000000000000000000000000002', Name: 'Cabin', Url: 'https://cabin.example.com', ServerName: 'Cabin', ServerId: 'c2d3e4f5g6h7j2k3m4n5p6q7r2s3t4u5', Mode: 'Pull',
        AllowPrivateNetwork: false, OfferDefaultLibraries: true, LibraryMappings: [libraryMapping('cabin', 0, 0)] }),
    server({ Key: 'e1000000000000000000000000000003', Name: 'Office', Url: 'https://office.example.com', ServerName: 'Office', ServerId: 'p3s5t7u2v4w6x2y3z4a5b6c7d2e3f4g5', Mode: 'Push',
        AllowPrivateNetwork: false, LibraryMappings: [libraryMapping('office', 0, 0)] }),
    server({ Key: 'e1000000000000000000000000000004', Name: 'Loft', Url: 'https://loft.example.com', ServerName: 'Loft', ServerId: 'q2r3s4t5u6v7w2x3y4z5a6b7c2d3e4f5', Mode: 'Sync', Role: 'Depot',
        AllowPrivateNetwork: false, ReaderRating: 'High' })
];
function serverKeyName(key) { return { e1000000000000000000000000000001: 'basement', e1000000000000000000000000000002: 'cabin', e1000000000000000000000000000003: 'office', e1000000000000000000000000000004: 'loft' }[key]; }

var config = {
    Servers: SERVERS,
    Role: 'Server', OwnUrls: ['https://livingroom.example.com', 'http://10.0.0.10:8096'], PlaysAsUserId: LOCAL_USERS[1].Id, ManagerServerId: '',
    DefaultOfferedLibraryIds: [LOCAL_LIBRARIES[0].ItemId, LOCAL_LIBRARIES[1].ItemId], BlockedServerIds: ['z7y6x5w4v3u2t7s6r5q4p3n2m7k6j5h4'],
    PoolSharePercent: 40, HoldersPerTitle: 2, PoolFillSpeedMbps: 100, MonthlyDataGb: 2000,
    EnableContentSync: true, TempDownloadPath: '/cache/zooid', IncludeCompanionFiles: true, TakeLinkImagesFromSource: true, StreamLinksDirectly: true, LinkCompatibility: 'CachedOnly', LinkMaxStreamsTotal: 6,
    LinkCacheSizing: 'Fixed', LinkCacheSizeGb: 500, LinkCachePercent: 50, LinkCachePath: '/cache/links', LinkCacheRetentionDays: 30, LinkCachePreCacheEpisodes: 2, LinkCacheRemovalOrder: 'LastPlayed',
    MaxConcurrentDownloads: 2, MaxDownloadSpeed: 200, DownloadSpeedUnit: 'Mbps', DownloadNewContentMode: 'Enabled', ReplaceExistingContentMode: 'Enabled',
    MissingContentAction: 'Keep', DetectUpdatedFiles: true, EnableBandwidthScheduling: true, ScheduledStartHour: 1, ScheduledEndHour: 7, ScheduledDownloadSpeed: 0, ScheduledDownloadSpeedUnit: 'Mbps',
    MinimumFreeDiskSpaceGb: 50, LastSyncEndTime: ago(47), EnableRecyclingBin: true, RecyclingBinPath: '/media/.recycle', RecyclingBinRetentionDays: 7,
    RemoveEmptyFoldersOnDelete: true, MaxRetryCount: 3,
    EnableMetadataSync: true, MetadataSyncPrecedence: 'Newest', MetadataSyncMetadata: true, MetadataSyncGenres: true, MetadataSyncTags: true, MetadataSyncStudios: true, MetadataSyncPeople: true,
    MetadataSyncImages: true, MetadataSyncFolderItems: true, MetadataSyncProvider: true, MetadataSyncSegmentProvider: true, MetadataSyncReplaceSegments: false, MetadataSyncRemoveSegments: true,
    MetadataSyncConsolidateIntros: true, MetadataSyncConsolidateOutros: false, MetadataSyncConsolidateOtherSegments: false, LastMetadataSyncTime: ago(46),
    EnablePeopleSync: true, PeopleSyncPrecedence: 'Rank', PeopleSyncImages: true, PeopleSyncProvider: true, LastPeopleSyncTime: ago(46),
    EnableHistorySync: true, HistorySyncFavorites: true, LastHistorySyncTime: ago(46),
    RefreshParallelism: 8, FullScanIntervalHours: 24, HintDebounceSeconds: 60, HintRetrySeconds: 30, HintRetryMaxMinutes: 60, HintMaxRetries: 0, HintRefusedRetryMinutes: 15, HintRefusedMaxRetries: 0,
    ConversionUse: 'All', ConversionFallback: 'Closest', ConversionContainers: ['Mp4', 'Mkv'], ConversionContainer: 'Mp4', ConversionVideoCodecs: ['Avc', 'Hevc'], ConversionVideoCodec: 'Hevc', ConversionHdr: ['Sdr', 'Hdr10', 'Hlg'], ConversionAudioCodecs: ['Aac', 'Ac3', 'Eac3'], ConversionAudioCodec: 'Aac', ConversionMaxChannels: 6, ConversionMusicFormats: ['Aac'], ConvertMaxStreams: 2, ConversionMaxHeight: 1080, ConversionMaxBitrateMbps: 20, ConversionMusicFormat: 'Aac', ConversionMusicBitrateKbps: 256, ConvertDownloads: true, ConvertedStorageGb: 100,
    DeepImageVerification: false, MirrorSyncedCollections: true, LastRunFailures: []
};

// A poster drawn from a seed: a gradient and a few soft shapes, so rows have art without showing any real title.
var PALETTES = [['#2f4858', '#86bbd8'], ['#5b2a86', '#f49d6e'], ['#1b4332', '#95d5b2'], ['#7f1d1d', '#fcd34d'], ['#1e3a8a', '#f0abfc'], ['#3f3f46', '#fde68a'], ['#0f766e', '#fda4af'], ['#78350f', '#93c5fd']];
function posterSvg(seed, wide) {
    var n = 0;
    for (var i = 0; i < seed.length; i++) n = (n * 31 + seed.charCodeAt(i)) >>> 0;
    var p = PALETTES[n % PALETTES.length];
    var w = wide ? 320 : 200, h = wide ? 180 : 300;
    var cx = w * 0.3 + (n % 80), cy = h * 0.3 + ((n >> 5) % 60);
    return '<svg xmlns="http://www.w3.org/2000/svg" width="' + w + '" height="' + h + '" viewBox="0 0 ' + w + ' ' + h + '"><defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1">' +
        '<stop offset="0" stop-color="' + p[0] + '"/><stop offset="1" stop-color="' + p[1] + '"/></linearGradient></defs><rect width="100%" height="100%" fill="url(#g)"/>' +
        '<circle cx="' + cx + '" cy="' + cy + '" r="' + (30 + n % 40) + '" fill="#fff" fill-opacity=".18"/>' +
        '<path d="M0 ' + (h * 0.72) + ' Q ' + (w * 0.4) + ' ' + (h * 0.55) + ' ' + w + ' ' + (h * 0.78) + ' V ' + h + ' H 0 Z" fill="#000" fill-opacity=".25"/></svg>';
}
function posterUrl(seed, wide) { return 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(posterSvg(seed, wide)); }

// What each server's library mappings hold here, as the LibraryStorage route counts them for the Storage tab.
var LIBRARY_STORAGE = {
    basement: [
        { SourceLibraryId: SOURCE_LIBRARIES.basement[0].Id, LocalLibraryId: LOCAL_LIBRARIES[0].ItemId, Copies: 1284, Links: 0, CachedLinks: 0, Queued: 3, Pending: 0, Errored: 0, CopyBytes: 6.42e12 },
        { SourceLibraryId: SOURCE_LIBRARIES.basement[1].Id, LocalLibraryId: LOCAL_LIBRARIES[1].ItemId, Copies: 38, Links: 3314, CachedLinks: 96, Queued: 0, Pending: 0, Errored: 2, CopyBytes: 81.2e9 },
        { SourceLibraryId: SOURCE_LIBRARIES.basement[2].Id, LocalLibraryId: LOCAL_LIBRARIES[2].ItemId, Copies: 212, Links: 0, CachedLinks: 0, Queued: 0, Pending: 4, Errored: 0, CopyBytes: 905e9 }
    ],
    cabin: [{ SourceLibraryId: SOURCE_LIBRARIES.cabin[0].Id, LocalLibraryId: LOCAL_LIBRARIES[0].ItemId, Copies: 47, Links: 0, CachedLinks: 0, Queued: 0, Pending: 0, Errored: 0, CopyBytes: 212e9 }]
};

// What each of Basement's libraries holds, for the Always keep and Library filter pickers on the Storage tab.
var SOURCE_ITEMS = {
    b2000000000000000000000000000001: [
        { Id: '72000000000000000000000000000011', Name: 'Harbor Lights', Year: 2022, Type: 'Movie' },
        { Id: '72000000000000000000000000000012', Name: 'Paper Planets', Year: 2020, Type: 'Movie' }
    ],
    b2000000000000000000000000000002: [
        { Id: '72000000000000000000000000000021', Name: 'Garden Detectives', Year: 2019, Type: 'Series' },
        { Id: '71000000000000000000000000000001', Name: 'The Lighthouse Keepers', Year: 2021, Type: 'Series' },
        { Id: '72000000000000000000000000000022', Name: 'Small Town Bakers', Year: 2023, Type: 'Series' }
    ],
    b2000000000000000000000000000003: [
        { Id: '72000000000000000000000000000031', Name: 'The Brave Little Kite', Year: 2018, Type: 'Movie' },
        { Id: '72000000000000000000000000000001', Name: 'Midnight Creatures', Year: 2019, Type: 'Movie' },
        { Id: '72000000000000000000000000000032', Name: 'Night Garden', Year: 2017, Type: 'Movie' }
    ]
};

// A user's picture: their initial on a colored circle.
function avatarUrl(userId) {
    var user = LOCAL_USERS.find(function (u) { return u.Id === userId; });
    if (!user) return '';
    var color = ['#00a4dc', '#aa5cc3', '#f2a541', '#4caf50'][LOCAL_USERS.indexOf(user)];
    return 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64"><circle cx="32" cy="32" r="32" fill="' + color + '"/>' +
        '<text x="32" y="43" font-family="sans-serif" font-size="32" fill="#fff" text-anchor="middle">' + user.Name.charAt(0).toUpperCase() + '</text></svg>');
}

// Content rows on the Sync tab.
function contentRow(n, path, libs, status, extra) {
    return Object.assign({ Id: n, SourceItemId: id(0x91000 + n), ServerKey: SERVERS[0].Key, SourcePath: path, SourceLibraryName: libs[0], LocalLibraryName: libs[1], Status: status,
        StorageMode: 'Copy', SourceSize: 4.2e9 + n * 3.1e8, SourceSizeFormatted: '', LastSyncTime: ago(60 * n), LocalPath: path.replace('/data/', '/media/') }, extra || {});
}
var CONTENT = [
    contentRow(1, '/data/movies/Harbor Lights (2022)/Harbor Lights (2022).mkv', ['Movies', 'Movies'], 'Queued', { SourceSizeFormatted: '6.8 GB' }),
    contentRow(2, '/data/shows/The Lighthouse Keepers/Season 01/The Lighthouse Keepers S01E04.mkv', ['Shows', 'TV Shows'], 'Synced', { StorageMode: 'Link', Cached: true }),
    contentRow(3, '/data/movies/Paper Planets (2020)/Paper Planets (2020).mkv', ['Movies', 'Movies'], 'Synced', { ConvertedSize: 1.9e9, ConvertedSizeFormatted: '1.8 GB', ConversionFormat: 'HEVC/AVC, AAC/AC3/EAC3, MP4/MKV, SDR/HDR10/HLG, 1080p, 20 Mbps, 6 ch' }),
    contentRow(4, '/data/family/The Brave Little Kite (2018)/The Brave Little Kite (2018).mp4', ['Family Movies', 'Kids'], 'Errored', { ErrorMessage: 'Not enough free space on /media/kids.' })
];

// Basement's content rows as the Storage tab's table lists them: copies, links, cached links, and permanent copies.
var STORAGE_ROWS = CONTENT.concat([
    contentRow(5, '/data/shows/Garden Detectives/Season 02/Garden Detectives S02E07.mkv', ['Shows', 'TV Shows'], 'Synced', { StorageMode: 'Copy', Kept: 'Hand', SourceSizeFormatted: '1.4 GB' }),
    contentRow(6, '/data/shows/Garden Detectives/Season 02/Garden Detectives S02E08.mkv', ['Shows', 'TV Shows'], 'Synced', { StorageMode: 'Link', Cached: true, CachedLastPlayedAt: ago(180), SourceSizeFormatted: '1.3 GB' }),
    contentRow(7, '/data/shows/Small Town Bakers/Season 01/Small Town Bakers S01E02.mkv', ['Shows', 'TV Shows'], 'Synced', { StorageMode: 'Link', SourceSizeFormatted: '980 MB' }),
    contentRow(8, '/data/shows/Small Town Bakers/Season 01/Small Town Bakers S01E03.mkv', ['Shows', 'TV Shows'], 'Synced', { StorageMode: 'Link', SourceSizeFormatted: '1.1 GB' }),
    contentRow(9, '/data/movies/Northern Static (2019)/Northern Static (2019).mkv', ['Movies', 'Movies'], 'Synced', { SourceSizeFormatted: '5.2 GB' }),
    contentRow(10, '/data/shows/The Lighthouse Keepers/Season 01/The Lighthouse Keepers S01E01.mkv', ['Shows', 'TV Shows'], 'Synced', { StorageMode: 'Copy', Kept: 'Pick', SourceSizeFormatted: '2.1 GB' })
]).map(function (row) { return Object.assign({ SourceSizeFormatted: '4.6 GB' }, row, { SourceSizeFormatted: row.SourceSizeFormatted || '4.6 GB' }); });

// Metadata rows on the Sync tab, and the detail of each.
function meta(o) {
    return Object.assign({ Name: '', OriginalTitle: null, Overview: '', OfficialRating: 'PG-13', CommunityRating: 7.4, PremiereDate: '2022-03-18T00:00:00Z', ProductionYear: 2022,
        Genres: ['Drama'], Tags: [], ProviderIds: { Tmdb: '100001', Imdb: 'tt0000001' }, LockData: false }, o);
}
var METADATA = [
    { Id: 501, SourceItemId: id(0x92001), LocalItemId: id(0x93001), ServerKey: SERVERS[0].Key, ItemName: 'Harbor Lights', SourceLibraryName: 'Movies', LocalLibraryName: 'Movies', Status: 'Queued',
      HasMetadataChanges: true, HasImagesChanges: true, HasSegmentsChanges: true, LastSyncTime: ago(46),
      SourcePath: '/data/movies/Harbor Lights (2022)/Harbor Lights (2022).mkv', LocalPath: '/media/movies/Harbor Lights (2022)/Harbor Lights (2022).mkv',
      MetadataChangesDetail: 'Overview, Tagline, Tags',
      ImagesChangesDetail: 'Backdrop',
      SourceMetadataValue: JSON.stringify(meta({ Name: 'Harbor Lights', Overview: 'A ferry captain and her daughter keep a small island town connected through one long winter.', Tagline: 'Every light leads home.', Genres: ['Drama', 'Family'], Tags: ['Winter', 'Islands'] })),
      LocalMetadataValue: JSON.stringify(meta({ Name: 'Harbor Lights', Overview: 'A ferry captain keeps a small island town connected.', Genres: ['Drama', 'Family'], Tags: ['Winter'] })),
      SourceImagesValue: JSON.stringify({ Primary: [{ Size: 412000 }], Backdrop: [{ Size: 1830000 }, { Size: 1720000 }], Logo: [{ Size: 64000 }] }),
      LocalImagesValue: JSON.stringify({ Primary: [{ Size: 412000 }], Backdrop: [{ Size: 1830000 }], Logo: [{ Size: 64000 }] }),
      SourcePeopleValue: JSON.stringify([{ Name: 'Mara Quinn' }, { Name: 'Theo Hart' }, { Name: 'June Okafor' }]),
      LocalPeopleValue: JSON.stringify([{ Name: 'Mara Quinn' }, { Name: 'Theo Hart' }, { Name: 'June Okafor' }]),
      SourceStudiosValue: JSON.stringify(['Northwind Pictures']), LocalStudiosValue: JSON.stringify(['Northwind Pictures']),
      SourceSegmentsValue: JSON.stringify({ Segments: [{ Type: 'Intro', StartTicks: 0, EndTicks: 860000000 }, { Type: 'Outro', StartTicks: 64350000000, EndTicks: 66120000000 }] }),
      LocalSegmentsValue: JSON.stringify({ Segments: [{ Type: 'Intro', StartTicks: 0, EndTicks: 860000000 }] }),
      Version: { ServerName: 'Basement', ServerId: SERVERS[0].ServerId, Timestamp: ago(14), IsThisServer: false } },
    { Id: 502, SourceItemId: id(0x92002), ServerKey: SERVERS[0].Key, ItemName: 'The Lighthouse Keepers', SourceLibraryName: 'Shows', LocalLibraryName: 'TV Shows', Status: 'Queued', HasPeopleChanges: true },
    { Id: 503, SourceItemId: id(0x92003), ServerKey: SERVERS[1].Key, ItemName: 'Paper Planets', SourceLibraryName: 'Movies', LocalLibraryName: 'Movies', Status: 'Queued', HasImagesChanges: true },
    { Id: 504, SourceItemId: id(0x92004), ServerKey: SERVERS[0].Key, ItemName: 'The Brave Little Kite', SourceLibraryName: 'Family Movies', LocalLibraryName: 'Kids', Status: 'Synced' },
    { Id: 505, SourceItemId: id(0x92005), ServerKey: SERVERS[0].Key, ItemName: 'Quiet Orbit', SourceLibraryName: 'Movies', LocalLibraryName: 'Movies', Status: 'Synced' },
    { Id: 506, SourceItemId: id(0x92006), ServerKey: SERVERS[1].Key, ItemName: 'Salt and Cedar', SourceLibraryName: 'Movies', LocalLibraryName: 'Movies', Status: 'Ignored' },
    { Id: 507, SourceItemId: id(0x92007), ServerKey: SERVERS[0].Key, ItemName: 'Station Eleven Road', SourceLibraryName: 'Movies', LocalLibraryName: 'Movies', Status: 'Errored', ErrorMessage: 'Basement did not answer in time.' },
    { Id: 508, SourceItemId: id(0x92008), ServerKey: SERVERS[0].Key, ItemName: 'Night Garden', SourceLibraryName: 'Family Movies', LocalLibraryName: 'Kids', Status: 'Synced' }
];

// The change queue: its counts and servers, and its rows, gathering here, sent to Basement and Office, and received from Basement.
var HINTS = {
    Pending: 2, Unmatched: 0,
    OutboundCounts: { Pending: 1, Sent: 3, Failed: 0 },
    InboundCount: 1, InboundFailingCount: 0,
    Peers: [
        { Key: SERVERS[0].Key, Name: 'Basement', LastAttempt: ago(3), Sends: null },
        { Key: SERVERS[2].Key, Name: 'Office', LastAttempt: ago(3), Sends: ['Metadata', 'People', 'Content'] }
    ]
};
var HINT_ROWS = [
    { Id: 'Inbound:12', Lane: 'Inbound', RowId: 12, Status: 'Received', Kind: 'Metadata', Title: 'The Lighthouse Keepers S01E04', ItemType: 'Episode', OriginItemId: id(0x92010), Destination: 'local', PeerKey: SERVERS[0].Key, PeerName: 'Basement', At: ago(0.1), Attempts: 0 },
    { Id: 'Gathering:0', Lane: 'Gathering', RowId: null, Status: 'Gathering', Kind: 'Metadata', Title: 'The Lighthouse Keepers', Subtitle: 'S01E05 · The Fog Bell', ItemType: 'Episode', ItemId: id(0x93002), Destination: '', At: ago(0.2), DueAt: ahead(0.8) },
    { Id: 'Gathering:1', Lane: 'Gathering', RowId: null, Status: 'Gathering', Kind: 'Content', Title: 'Harbor Lights', Subtitle: '2022', ItemType: 'Movie', ItemId: id(0x93001), Destination: '', At: ago(0.4), DueAt: ahead(0.6) },
    { Id: 'Outbound:31', Lane: 'Outbound', RowId: 31, Status: 'Pending', Kind: 'Metadata', Title: 'Paper Planets', Subtitle: '2020', ItemType: 'Movie', ItemId: id(0x93003), Destination: SERVERS[0].Key, PeerKey: SERVERS[0].Key, PeerName: 'Basement', At: ago(1.5), Attempts: 0 },
    { Id: 'Outbound:30', Lane: 'Outbound', RowId: 30, Status: 'Sent', Kind: 'Metadata', Title: 'Paper Planets', Subtitle: '2020', ItemType: 'Movie', ItemId: id(0x93003), Destination: SERVERS[2].Key, PeerKey: SERVERS[2].Key, PeerName: 'Office', At: ago(3), Attempts: 1 },
    { Id: 'Outbound:29', Lane: 'Outbound', RowId: 29, Status: 'Sent', Kind: 'Metadata', Title: 'Night Garden', Subtitle: '2017', ItemType: 'Movie', ItemId: id(0x93004), Destination: SERVERS[0].Key, PeerKey: SERVERS[0].Key, PeerName: 'Basement', At: ago(9), Attempts: 1 },
    { Id: 'Outbound:28', Lane: 'Outbound', RowId: 28, Status: 'Sent', Kind: 'People', Title: 'Alex Rivera', ItemType: 'Person', ItemId: id(0x93005), Destination: SERVERS[0].Key, PeerKey: SERVERS[0].Key, PeerName: 'Basement', At: ago(22), Attempts: 1 }
];
function hintRows(q) {
    var where = q.get('filter'), status = q.get('filter2');
    return HINT_ROWS.filter(function (r) {
        if (where && r.Destination !== where && !(where !== 'local' && r.Destination === '')) return false;
        return !status || r.Status === status;
    });
}

// The last ten scans of each sync type, and a month of link streams.
function runs(rows) {
    return rows.map(function (r, i) { return { FinishedAt: new Date(now - (rows.length - i) * 86400000 + 3 * 3600000).toISOString(), Added: r[0], Updated: r[1], Removed: r[2] }; });
}
function streamDays() {
    var days = [];
    for (var i = 29; i >= 0; i--) { var d = new Date(now - i * 86400000); days.push(d.getFullYear() + '-' + ('0' + (d.getMonth() + 1)).slice(-2) + '-' + ('0' + d.getDate()).slice(-2)); }
    return days;
}
var STATISTICS = {
    Types: [
        { Key: 'Content', Runs: runs([[14, 3, 0], [2, 1, 0], [0, 4, 1], [6, 0, 0], [1, 2, 0], [0, 0, 2], [9, 5, 0], [3, 1, 0], [0, 2, 0], [5, 3, 1]]) },
        { Key: 'Metadata', Runs: runs([[14, 6, 0], [2, 9, 0], [0, 3, 1], [6, 12, 0], [1, 4, 0], [0, 7, 2], [9, 5, 0], [3, 8, 0], [0, 2, 0], [5, 10, 1]]) }
    ],
    Files: [
        { ServerKey: SERVERS[0].Key, Name: 'Basement', Copies: 412, Links: 238, CachedLinks: 31 },
        { ServerKey: SERVERS[1].Key, Name: 'Cabin', Copies: 96, Links: 0, CachedLinks: 0 }
    ],
    LinkStreams: {
        Days: streamDays(),
        Servers: [
            { Key: SERVERS[0].Key, Name: 'Basement', Streams: [2, 3, 1, 4, 2, 5, 3, 2, 1, 3, 4, 6, 2, 3, 1, 2, 4, 3, 5, 2, 1, 3, 2, 4, 3, 2, 5, 4, 3, 2] }
        ]
    }
};

// Zooid's newest activity log entries, as the Activity route gives them, newest first.
function activityEntry(minutesAgo, name, overview, type, severity) {
    return { Date: new Date(now - minutesAgo * 60000).toISOString(), Name: name, Overview: overview, Type: type, Severity: severity || 'Information' };
}
var ACTIVITY = [
    activityEntry(4, 'Items synced', 'Synced 12 items from Basement (9) and Cabin (3)', 'Zooid.HintsApplied'),
    activityEntry(38, 'Changes paused', 'Paused 3 changes to Office until 6:30 PM because it could not be reached', 'Zooid.PeerPaused', 'Warning'),
    activityEntry(125, 'Items synced', 'Synced 4 items from Cabin', 'Zooid.HintsApplied'),
    activityEntry(310, 'Items not applied yet', '2 items from Basement could not be applied yet and will be retried', 'Zooid.HintsRetrying', 'Warning'),
    activityEntry(1500, 'Items failed for a day', '3 items have failed on every run for a day and are still being retried. Filter each sync type\'s table by Errored to see each one', 'ZooidAttention', 'Warning'),
    activityEntry(2900, 'Changes rejected', 'Marked 2 changes failed, since Office rejected the request as malformed', 'Zooid.HintRejected', 'Error'),
    activityEntry(4400, 'Changes resent', 'Resent 5 changes that Basement lost before finishing', 'Zooid.HintResent', 'Warning'),
    activityEntry(5800, 'Items not synced', 'Did not sync 3 items from Cabin: filtered out (2) and ignored here', 'Zooid.HintsDropped')
];

// The Connections route: this server's fingerprint, the connections, what waits, started joins, open codes, and blocked IDs.
function CONNECTIONS() {
    return {
        ServerId: 'r4t6y2u3i5o7p2a3s4d5f6g7h2j3k4l5', Fingerprint: 'R4T6-Y2U3-I5O7',
        Connections: SERVERS.map(function (s) { return { ServerId: s.ServerId, Fingerprint: fingerprint(s.ServerId), Name: s.Name, Role: s.Identity.Role, Url: s.Url, Direction: s.Mode, Enabled: s.IsEnabled, IsManager: false, ManagedHere: s.Name === 'Loft', LastCallerAddress: '198.51.100.' + (20 + SERVERS.indexOf(s)), LastCalledUnix: Math.floor(Date.now() / 1000) - 120, LastCallRefused: false }; }),
        Pending: [{ Kind: 'Join', ServerId: 'g2h3j4k5m6n7p2q3r4s5t6u7v2w3x4y5', Fingerprint: 'G2H3-J4K5-M6N7', Name: 'Garage', IntroducerName: '', IntroducerId: '', ArrivedUnix: Math.floor(Date.now() / 1000) - 600, Ignored: false },
            { Kind: 'Introduction', ServerId: 'b2c3d4e5f6g7h2j3k4m5n6p7q2r3s4t5', Fingerprint: 'B2C3-D4E5-F6G7', Name: 'Studio', IntroducerName: 'Basement', IntroducerId: SERVERS[0].ServerId, ArrivedUnix: Math.floor(Date.now() / 1000) - 7200, Ignored: false }],
        Codes: [{ CodeId: 'o7uBOmEWIzavtU17', ExpiresUnix: Math.floor(Date.now() / 1000) + 80000, AcceptOnUse: true, Used: false }],
        Outgoing: [{ ServerId: 'h2j3k4m5n6p7q2r3s4t5u6v7w2x3y4z5', Fingerprint: 'H2J3-K4M5-N6P7', Url: 'https://lakehouse.example.com', LastAnswer: "Waiting for the other server's admin to accept.", LastAskedUnix: Math.floor(Date.now() / 1000) - 120, ExpiresUnix: Math.floor(Date.now() / 1000) + 60000 }],
        Blocked: config.BlockedServerIds
    };
}

// The Connections table's rows, as the Rows route lists them.
function connectionRows() {
    var o = CONNECTIONS();
    var rows = o.Connections.map(function (c, i) { return { Id: 'connection:' + c.ServerId, State: c.Enabled ? 'Connected' : 'Off', ServerId: c.ServerId, Fingerprint: c.Fingerprint, Name: c.Name, Role: c.Role, Url: c.Url, Direction: c.Direction, Rank: i + 1, IsManager: c.IsManager, ManagedHere: c.ManagedHere }; });
    o.Pending.forEach(function (p) { rows.push({ Id: 'waiting:' + p.ServerId, State: p.Ignored ? 'Ignored' : 'Waiting', ServerId: p.ServerId, Fingerprint: p.Fingerprint, Name: p.Name, PendingKind: p.Kind, IntroducerName: p.IntroducerName, IntroducerId: p.IntroducerId, AtUnix: p.ArrivedUnix }); });
    o.Outgoing.forEach(function (j) { rows.push({ Id: 'joining:' + j.ServerId, State: 'Joining', ServerId: j.ServerId, Fingerprint: j.Fingerprint, Name: j.Url, Url: j.Url, LastAnswer: j.LastAnswer, ExpiresUnix: j.ExpiresUnix }); });
    o.Blocked.forEach(function (id) { rows.push({ Id: 'blocked:' + id, State: 'Blocked', ServerId: id, Fingerprint: fingerprint(id), Name: fingerprint(id) }); });
    return rows;
}

// The titles the pool cache holds, for the Storage page.
var POOL_TITLES = [
    { TitleId: 't1', Name: 'The Lighthouse Keepers', Source: 'Basement', Reason: 'Watching', Bytes: 41e9, Score: 0.82 },
    { TitleId: 't2', Name: 'Harbor Lights (2022)', Source: 'Cabin', Reason: 'New', Bytes: 9e9, Score: 0.71 },
    { TitleId: 't3', Name: 'Paper Planets (2020)', Source: 'Basement', Reason: 'Random', Bytes: 6e9, Score: 0.12 }
];

function page(list, q) {
    var skip = +(q.get('skip') || q.get('Skip') || 0), take = +(q.get('take') || q.get('Take') || 50);
    return { Items: list.slice(skip, skip + take), TotalCount: list.length };
}
function filtered(list, q) {
    var status = q.get('status'), search = (q.get('search') || q.get('Search') || '').toLowerCase();
    return list.filter(function (r) {
        if (status && r.Status !== status) return false;
        if (search && JSON.stringify(r).toLowerCase().indexOf(search) < 0) return false;
        return true;
    });
}
function counts(list) {
    var c = { Synced: 0, Queued: 0, Errored: 0, Ignored: 0 };
    list.forEach(function (r) { c[r.Status] = (c[r.Status] || 0) + 1; });
    return c;
}
// What Loft, a depot this server manages, shows its manager.
function MANAGED_LOFT() {
    var me = server({ Key: 'f1000000000000000000000000000001', Name: '', Url: 'https://livingroom.example.com', ServerName: 'Living Room', ServerId: 'm2n3p4q5r6s7t2u3v4w5x6y7z2a3b4c5', Mode: 'Pull' });
    var basement = server({ Key: 'f1000000000000000000000000000002', Name: '', Url: 'http://basement:8096', ServerName: 'Basement', ServerId: 'k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5', Mode: 'Pull' });
    return {
        Name: 'Loft',
        ManagerServerId: me.Identity.ServerId,
        Cache: { LinkCacheSizing: 'Fixed', LinkCacheSizeGb: 4000, LinkCachePercent: 50, LinkCachePath: '/mnt/pool', LinkCacheRetentionDays: 30, LinkCachePreCacheEpisodes: 2, LinkCacheRemovalOrder: 'LastPlayed', PoolSharePercent: 80, HoldersPerTitle: 2, PoolFilesPerRun: 25, PoolGbPerRun: 100, PoolFillSpeedMbps: 200, MonthlyDataGb: 0 },
        Pool: { Enabled: true, SetUp: true, Online: true, UsedBytes: 2.1e12, LimitBytes: 3.2e12, Titles: 212, MonthUsedBytes: 640e9, MonthLimitBytes: 0 },
        Servers: [me, basement],
        DefaultOfferedLibraryIds: [],
        Libraries: [{ Id: 'd1000000000000000000000000000001', Name: 'Movies', Locations: ['/mnt/pool/movies'] }, { Id: 'd1000000000000000000000000000002', Name: 'Shows', Locations: ['/mnt/pool/shows'] }],
        Users: [{ Id: 'd2000000000000000000000000000001', Name: 'Pool' }]
    };
}

// What Basement offers for history, and what jordan's match with it holds.
var HISTORY_USERS = [{ Id: 'c5000000000000000000000000000001', Name: 'Jordan' }, { Id: 'c5000000000000000000000000000002', Name: 'Sam' }];
SERVERS[0].HistoryUserIds = [LOCAL_USERS[0].Id];
SERVERS[0].HistoryMatches = [{ SourceUserId: HISTORY_USERS[0].Id, SourceUserName: 'Jordan', LocalUserId: LOCAL_USERS[1].Id }];
var HISTORY = [
    ['Harbor Lights', true, 2, 0, 38, true], ['The Lighthouse Keepers', false, 0, 18e9, 95, false], ['Paper Moons', true, 1, 0, 1500, false],
    ['Northern Line', true, 1, 0, 2900, false], ['A Quiet Orchard', false, 1, 9e9, 4300, true]
].map(function (r, i) {
    return { ItemId: id(0x97001 + i), Name: r[0], UserName: 'jordan', SourceUserName: 'Jordan', ServerName: 'Basement', Played: r[1], PlayCount: r[2], PositionTicks: r[3], LastPlayed: ago(r[4]), Favorite: r[5], SyncedAt: ago(r[4]) };
});
var HISTORY_STATUS = {
    Synced: 963, Watched: 921, InProgress: 14, Errored: 0, LastSyncTime: ago(46),
    Matches: [{ ServerId: SERVERS[0].Identity.ServerId, ServerName: 'Basement', SourceUserName: 'Jordan', UserName: 'jordan', Problem: null }],
    Days: [2, 5, 3, 0, 8, 6, 4, 1, 3, 7, 2, 5, 9, 4].map(function (n) { return { Updated: n }; })
};

function route(path, q, method, body) {
    if (path === 'Hints/CheckPeer') return { Reachable: true, HasPlugin: true };
    if (path === 'Connections') return CONNECTIONS();
    if (path === 'Connections/Rows') return page(connectionRows(), q);
    if (/^Connections\/[^/]+\/Managed\/Connections\/[^/]+\/Libraries$/.test(path)) return [{ Id: 'b5000000000000000000000000000001', Name: 'Movies', Locations: ['/data/movies'] }, { Id: 'b5000000000000000000000000000002', Name: 'Shows', Locations: ['/data/shows'] }];
    if (/^Connections\/[^/]+\/Managed$/.test(path)) return MANAGED_LOFT();
    if (path === 'Cache/Pool') return { Enabled: true, SetUp: true, Online: true, UsedBytes: 182e9, LimitBytes: 200e9, Titles: 64, MonthUsedBytes: 412e9, MonthLimitBytes: 2000e9 };
    if (path === 'Cache/Pool/Titles') return page(POOL_TITLES, q);
    if (path === 'Cache/Pool/Space') return page([{ ServerId: 'me', Name: 'Living Room', IsThisServer: true, IsDepot: false, HasPool: true, UsedBytes: 182e9, PoolBytes: 200e9 }].concat(SERVERS.map(function (s, i) {
        return { ServerId: s.Identity.ServerId, Name: s.Name, IsThisServer: false, IsDepot: s.Identity.Role === 'Depot', HasPool: i !== 2, UsedBytes: [640e9, 90e9, 0, 3.1e12][i], PoolBytes: [800e9, 250e9, 0, 4e12][i] };
    })), q);
    if (path === 'Config/SourceLibraries') return SOURCE_LIBRARIES[serverKeyName(body.ServerKey)] || [];
    if (path === 'Library/VirtualFolders') return LOCAL_LIBRARIES;
    if (path === 'Users') return LOCAL_USERS;
    if (path === 'Statistics') return STATISTICS;
    if (path === 'Activity') return ACTIVITY.slice(0, +(q.get('limit') || 20));
    if (path === 'Hints') return HINTS;
    if (path === 'Hints/Rows') return page(hintRows(q), q);
    if (path === 'Hints/Version') { var m = METADATA.find(function (r) { return r.LocalItemId === q.get('localItemId'); }); return m && m.Version || {}; }
    if (path === 'Sync/Content/Status') return Object.assign(counts(CONTENT), { PendingDownload: 0, PendingReplacement: 0, PendingDeletion: 0, Deleting: 0 });
    if (path === 'Sync/Content/PendingSize') return { TotalPendingBytes: 7.3e9 };
    if (path === 'Sync/Content/Items') {
        var storage = q.get('storage');
        if (q.get('serverKey')) {
            if (q.get('serverKey') !== SERVERS[0].Key) return page([], q);
            return page(filtered(STORAGE_ROWS, q).filter(function (r) {
                var link = r.StorageMode === 'Link';
                if (storage === 'Copy' && link) return false;
                if (storage === 'Link' && !link) return false;
                if (q.get('cached') && !r.Cached) return false;
                return true;
            }), q);
        }
        if (storage) return { Items: [], TotalCount: storage === 'Copy' ? 1284 : q.get('cached') ? 96 : 3410 };
        return page(filtered(CONTENT, q), q);
    }
    if (path === 'Sync/Metadata/Status') return counts(METADATA);
    if (path === 'Sync/Metadata/Items') return page(filtered(METADATA, q), q);
    if (/^Sync\/Metadata\/Items\/\d+$/.test(path)) return METADATA.find(function (r) { return String(r.Id) === path.split('/')[3]; }) || null;
    if (path === 'Sync/Content/Converters') return [{ Name: 'Basement', Reachable: true, Converts: true }, { Name: 'Cabin', Reachable: true, Converts: false }];
    if (path === 'Cache/Links') return { Enabled: true, LimitBytes: 500e9, UsedBytes: 318e9 };
    if (path === 'Config/Tables') return { Content: 1248, Metadata: 860, People: 412, History: 963 };
    if (path === 'Sync/Content/Libraries') return LIBRARY_STORAGE[serverKeyName(q.get('serverKey'))] || [];
    if (path === 'Config/SourceLibraries/Items') return page((SOURCE_ITEMS[q.get('libraryId')] || []).filter(function (i) { return !q.get('search') || i.Name.toLowerCase().indexOf(q.get('search').toLowerCase()) >= 0; }), q);
    if (path === 'Sync/People/Status') return { Synced: 734, Queued: 2, Errored: 0, Ignored: 0 };
    if (path === 'Sync/History/Status') return HISTORY_STATUS;
    if (path === 'Sync/History/Items') return page(HISTORY.filter(function (r) { return !q.get('search') || r.Name.toLowerCase().indexOf(q.get('search').toLowerCase()) >= 0; }), q);
    if (/^Sync\/History\/Users\/[^/]+$/.test(path)) return HISTORY_USERS;
    window.__unrouted = (window.__unrouted || []).concat(method + ' ' + path);
    return {};
}

window.__saved = [];
window.ApiClient = {
    serverAddress: function () { return 'https://jellyfin.example.com'; },
    getUrl: function (p, q) { return 'https://jellyfin.example.com/' + String(p).replace(/^\//, '') + (q ? '?' + new URLSearchParams(q) : ''); },
    getCurrentUserId: function () { return LOCAL_USERS[0].Id; },
    getPluginConfiguration: function () { return Promise.resolve(clone(config)); },
    updatePluginConfiguration: function (pluginId, c) { window.__saved.push(clone(c)); config = clone(c); return Promise.resolve({}); },
    getUsers: function () { return Promise.resolve(clone(LOCAL_USERS)); },
    getVirtualFolders: function () { return Promise.resolve(clone(LOCAL_LIBRARIES)); },
    getSystemInfo: function () { return Promise.resolve({ ServerName: 'Living Room', Version: '12.4.0' }); },
    getPublicSystemInfo: function () { return Promise.resolve({ ServerName: 'Living Room', Version: '12.4.0' }); },
    getScheduledTasks: function () { return Promise.resolve([]); },
    getImageUrl: function (itemId, o) { return posterUrl(String(itemId), false); },
    getUserImageUrl: function (userId) { return avatarUrl(userId); },
    getJSON: function (url) { return ApiClient.fetch({ url: url, type: 'GET', dataType: 'json' }); },
    ajax: function (o) { return ApiClient.fetch(o); },
    fetch: function (o) {
        var url = new URL(o.url || String(o));
        var path = url.pathname.replace(/^\//, '').replace(/^Zooid\//, '');
        var body = o.data ? JSON.parse(o.data) : {};
        return Promise.resolve().then(function () {
            if (path === 'Config/Image') {
                var key = url.searchParams.get('itemId');
                return url.searchParams.get('user') === 'true' ? { ok: false } : new Response(new Blob([posterSvg(key, false)], { type: 'image/svg+xml' }));
            }
            return clone(route(path, url.searchParams, o.type || 'GET', body));
        });
    },
    sendMessage: function () {}, sendWebSocketMessage: function () {}
};
window.Dashboard = { alert: function (m) { console.error('Dashboard.alert used: ' + m); }, processPluginConfigurationUpdateResult: function () {}, showLoadingMsg: function () {}, hideLoadingMsg: function () {} };

// Draws the dashboard header and its tabs, as Jellyfin's LibraryMenu.setTabs does for a plugin page.
window.LibraryMenu = {
    setTabs: function (key, index, getTabs) {
        var tabs = typeof getTabs === 'function' ? getTabs() : getTabs;
        var host = document.getElementById('jfTabs');
        if (!host) return;
        host.innerHTML = (tabs || []).map(function (t, i) {
            return '<a class="jfTab' + (i === index ? ' jfTabActive' : '') + '">' + t.name + '</a>';
        }).join('');
    }
};
