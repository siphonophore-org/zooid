using System;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// Marks a signed route that streams file bytes. Its answer is not buffered or signed, since its bytes are checked piece by piece instead.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ZooidStreamAttribute : Attribute
{
}
