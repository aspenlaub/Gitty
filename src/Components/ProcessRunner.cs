using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Aspenlaub.Net.GitHub.CSharp.Gitty.Interfaces;
using Aspenlaub.Net.GitHub.CSharp.Pegh.Entities;
using Aspenlaub.Net.GitHub.CSharp.Pegh.Extensions;
using Aspenlaub.Net.GitHub.CSharp.Pegh.Interfaces;
using Aspenlaub.Net.GitHub.CSharp.Skladasu.Interfaces;
using Microsoft.Extensions.Logging;

namespace Aspenlaub.Net.GitHub.CSharp.Gitty.Components;

public class ProcessRunner(ISimpleLogger simpleLogger, IMethodNamesFromStackFramesExtractor methodNamesFromStackFramesExtractor)
        : IProcessRunner {
    public async Task RunProcessAsync(string executableFileName, string arguments, IFolder workingFolder,
            IErrorsAndInfos errorsAndInfos, CancellationToken cancellationToken) {
        using (simpleLogger.BeginScope(SimpleLoggingScopeId.Create(nameof(ProcessRunner)))) {
            IList<string> methodNamesFromStack = methodNamesFromStackFramesExtractor.ExtractMethodNamesFromStackFrames();
            simpleLogger.LogInformationWithCallStack($"Running {executableFileName} with arguments {arguments} in {workingFolder.FullName}", methodNamesFromStack);
            using (Process process = CreateProcess(executableFileName, arguments, workingFolder)) {
                try {
                    var outputTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var errorTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                    process.OutputDataReceived += (_, e) => OnDataReceived(e, outputTcs, errorsAndInfos.Infos, LogLevel.Information);
                    process.ErrorDataReceived += (_, e) => OnDataReceived(e, errorTcs, errorsAndInfos.Errors, LogLevel.Error);

                    process.EnableRaisingEvents = true;
                    process.Exited += (_, _) => simpleLogger.LogInformationWithCallStack("Process exited", methodNamesFromStack);

                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();

                    await process.WaitForExitAsync(cancellationToken);

                    using var streamDrainCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    streamDrainCts.CancelAfter(TimeSpan.FromSeconds(3));

                    try {
                        await Task.WhenAll(
                            outputTcs.Task.WaitAsync(cancellationToken),
                            errorTcs.Task.WaitAsync(cancellationToken)
                        );
                    } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
                    }
            } catch (Exception e) {
                    errorsAndInfos.Errors.Add($"Process failed: {e.Message}");
                    return;
                }
            }

            simpleLogger.LogInformationWithCallStack("Process completed", methodNamesFromStack);
        }
    }

    private void OnDataReceived(DataReceivedEventArgs e, TaskCompletionSource completionSource, ICollection<string> messages, LogLevel logLevel) {
        if (e.Data == null) {
            completionSource.TrySetResult();
            return;
        }

        messages.Add(e.Data);
        using (simpleLogger.BeginScope(SimpleLoggingScopeId.Create(nameof(OnDataReceived)))) {
            IList<string> methodNamesFromStack = methodNamesFromStackFramesExtractor.ExtractMethodNamesFromStackFrames();
            switch (logLevel) {
                case LogLevel.Warning:
                    simpleLogger.LogWarningWithCallStack(e.Data, methodNamesFromStack);
                    break;
                case LogLevel.Error:
                    simpleLogger.LogErrorWithCallStack(e.Data, methodNamesFromStack);
                    break;
                case LogLevel.Trace:
                case LogLevel.Debug:
                case LogLevel.Information:
                case LogLevel.Critical:
                case LogLevel.None:
                default:
                    simpleLogger.LogInformationWithCallStack(e.Data, methodNamesFromStack);
                    break;
            }
        }
    }

    private static Process CreateProcess(string executableFileName, string arguments, IFolder workingFolder) {
        var process = new Process {
            StartInfo = {
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
                FileName = executableFileName,
                Arguments = arguments,
                WorkingDirectory = workingFolder.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        process.StartInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        process.StartInfo.Environment["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"] = "1";

        return process;
    }
}