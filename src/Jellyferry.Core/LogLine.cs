using System;
using Microsoft.Extensions.Logging;

namespace Jellyferry.Core;

/// <summary>
/// A message that Jellyferry logged.
/// </summary>
/// <param name="Time">When.</param>
/// <param name="Level">How serious it is.</param>
/// <param name="Message">The message, without keys, addresses and links.</param>
public sealed record LogLine(DateTimeOffset Time, LogLevel Level, string Message);
