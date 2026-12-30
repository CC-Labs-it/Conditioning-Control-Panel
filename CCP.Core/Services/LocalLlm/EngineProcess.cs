using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>How to start one engine server. Secrets go in <paramref name="Environment"/> (added to the app's own),
/// never in <paramref name="Arguments"/>: other users can read a command line.</summary>
public sealed record EngineLaunch(string Executable, IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment, string WorkingDirectory, Uri HealthUrl);

/// <summary>The OS side of a supervised engine; each head implements it.</summary>
public interface IEngineProcessHost
{
    /// <summary>Starts the server so that it cannot outlive the app. Throws when it cannot be started.</summary>
    IEngineProcess Start(EngineLaunch launch);
}

public interface IEngineProcess
{
    /// <summary>Completes with the exit code once the server and its children are gone; never faults.</summary>
    Task<int> Exited { get; }

    /// <summary>The last output lines, oldest first. Show them to the user only: they may hold chat text, so never log them.</summary>
    IReadOnlyList<string> OutputTail { get; }

    /// <summary>The server answers: remember its identity, so a later run can recognise a leftover.</summary>
    void MarkReady();

    /// <summary>Asks nicely for <paramref name="grace"/>, then kills the whole tree. Throws <see cref="TimeoutException"/>
    /// when even that does not end it.</summary>
    Task StopAsync(TimeSpan grace);
}
