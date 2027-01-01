using System;

namespace Jellyferry.Core.Library;

/// <summary>
/// A user with folders of their own.
/// </summary>
/// <param name="UserId">The user's ID.</param>
/// <param name="Name">What tells the folders apart, usually the user's name when they were created.</param>
public sealed record LibraryOwner(Guid UserId, string Name);
