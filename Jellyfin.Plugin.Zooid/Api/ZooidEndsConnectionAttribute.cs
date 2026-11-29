using System;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// Marks the signed route a connection calls to end itself. Its caller passes while turned off here or outside its address lock, since the route only removes the caller.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ZooidEndsConnectionAttribute : Attribute
{
}
