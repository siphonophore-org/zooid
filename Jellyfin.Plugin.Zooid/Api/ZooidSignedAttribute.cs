using System;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// Marks a peer controller or route whose requests must be signed by an accepted connection.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ZooidSignedAttribute : TypeFilterAttribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidSignedAttribute"/> class.
    /// </summary>
    public ZooidSignedAttribute()
        : base(typeof(ZooidSignedFilter))
    {
    }
}
