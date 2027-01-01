namespace Jellyferry.Core;

/// <summary>
/// An account at a debrid service that can be read and added to.
/// </summary>
public interface IDebridAccount : IDebridProvider, IDebridAdder
{
}
