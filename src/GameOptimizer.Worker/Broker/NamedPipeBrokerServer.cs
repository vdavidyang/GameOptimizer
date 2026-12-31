using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GameOptimizer.Core.Broker;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>One-shot elevated broker server. It accepts exactly one validated request and exits.</summary>
internal sealed partial class NamedPipeBrokerServer
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan DefaultIdentityTimeout = TimeSpan.FromSeconds(5);
    private const int TokenElevation = 20;
    private const int TokenIntegrityLevel = 25;
    private const uint HighIntegrityRid = 0x3000;

    private readonly string _pipeName;
    private readonly SecurityIdentifier _expectedClientSid;
    private readonly Func<BrokerRequest, BrokerResponse> _applyRequest;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _connectionTimeout;
    private readonly TimeSpan _requestTimeout;
    private readonly TimeSpan _identityTimeout;
    private readonly Func<NamedPipeServerStream, string?> _clientSidResolver;
    private readonly Func<NamedPipeServerStream, bool> _clientTrustEvaluator;

    public NamedPipeBrokerServer(
        string pipeName,
        string expectedClientSid,
        Func<BrokerRequest, BrokerResponse> applyRequest,
        ILogger logger,
        TimeProvider? clock = null,
        TimeSpan? connectionTimeout = null,
        TimeSpan? requestTimeout = null,
        Func<NamedPipeServerStream, string?>? clientSidResolver = null,
        TimeSpan? identityTimeout = null,
        Func<NamedPipeServerStream, bool>? clientTrustEvaluator = null)
    {
        _pipeName = pipeName;
        _expectedClientSid = new SecurityIdentifier(expectedClientSid);
        _applyRequest = applyRequest;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _connectionTimeout = connectionTimeout ?? BrokerProtocol.ConnectionTimeout;
        _requestTimeout = requestTimeout ?? BrokerProtocol.ResponseTimeout;
        _identityTimeout = identityTimeout ?? DefaultIdentityTimeout;
        _clientSidResolver = clientSidResolver ?? ResolveClientSid;
        // 未显式指定身份解析器时按生产口径强制高完整性 / 提升令牌校验；测试显式注入假解析器时
        // 默认不访问真实令牌（可用 clientTrustEvaluator 显式驱动拒绝分支）。
        _clientTrustEvaluator = clientTrustEvaluator ?? (clientSidResolver is null
            ? IsClientElevatedHighIntegrity
            : static _ => true);
    }

    public async Task<int> RunAsync()
    {
        using var server = CreatePipe();
        using var connectTimeout = new CancellationTokenSource(_connectionTimeout);
        try
        {
            await server.WaitForConnectionAsync(connectTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Broker 管道连接超时：{PipeName}", _pipeName);
            return WorkerExitCodes.Failure;
        }

        // 命名管道协议要求客户端先写出数据后才允许模拟（RunAsClient 在首次读/写前抛 IOException）。
        // 因此先读取有界请求帧，再在执行用例之前校验客户端 SID 与提升/完整性令牌。
        using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        string? line;
        try
        {
            line = await ReadBoundedLineAsync(reader, BrokerProtocol.MaxFrameBytes, _requestTimeout).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            line = null;
            await WriteResponseAsync(server,
                new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.Unavailable, "broker request timed out"),
                CancellationToken.None).ConfigureAwait(false);
            return WorkerExitCodes.Failure;
        }

        string? clientSid = null;
        var clientTrusted = false;
        var identityTimedOut = false;
        try
        {
            // 身份解析涉及命名管道模拟与令牌查询，必须在有界时间内完成，不能无界卡住一次性服务。
            (clientSid, clientTrusted) = await Task.Run(() =>
            {
                var sid = _clientSidResolver(server);
                return (sid, sid is not null && _clientTrustEvaluator(server));
            }).WaitAsync(_identityTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            identityTimedOut = true;
            _logger.LogWarning("Broker 客户端身份 / 完整性校验超时（{Timeout}）", _identityTimeout);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Broker 无法读取客户端身份或令牌完整性");
        }

        if (identityTimedOut)
        {
            await WriteResponseAsync(server,
                new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.Unavailable, "client identity check timed out"),
                CancellationToken.None).ConfigureAwait(false);
            return WorkerExitCodes.Failure;
        }

        if (!string.Equals(clientSid, _expectedClientSid.Value, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Broker 拒绝客户端身份：预期 {ExpectedSid}，实际 {ClientSid}", _expectedClientSid.Value, clientSid ?? "unknown");
            await WriteResponseAsync(server,
                new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.ClientIdentityMismatch, "client identity does not match"),
                CancellationToken.None).ConfigureAwait(false);
            return WorkerExitCodes.Failure;
        }

        if (!clientTrusted)
        {
            // DACL 只校验用户 SID 时，同一用户的中完整性进程也能连接并借高权限管道写 IFEO。
            // 要求客户端令牌为 High Integrity 且已提升，阻止同用户非提升进程借用提权写面。
            _logger.LogWarning("Broker 拒绝非提升 / 非高完整性客户端令牌（SID 匹配但完整性不足）：{ClientSid}", clientSid);
            await WriteResponseAsync(server,
                new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.ClientIdentityMismatch, "client token is not elevated high integrity"),
                CancellationToken.None).ConfigureAwait(false);
            return WorkerExitCodes.Failure;
        }

        BrokerResponse response;
        BrokerRequest? request = null;
        if (string.IsNullOrWhiteSpace(line))
        {
            response = new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.InvalidRequest, "request frame is missing or too large");
        }
        else
        {
            try
            {
                request = JsonSerializer.Deserialize<BrokerRequest>(line, Json);
            }
            catch (JsonException)
            {
                // The invalid payload is reported below with a stable outcome code.
            }

            response = Handle(request);
        }

        _logger.LogInformation(
            "Broker 请求结束：{RequestId} {Command} {ProcessName} {CpuPriority} {IoPriority} {OutcomeCode}",
            request?.RequestId ?? response.RequestId,
            request?.Command ?? "unknown",
            request?.ProcessName ?? "unknown",
            request?.CpuPriority,
            request?.IoPriority,
            response.OutcomeCode);
        await WriteResponseAsync(server, response, CancellationToken.None).ConfigureAwait(false);
        return response.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    private BrokerResponse Handle(BrokerRequest? request)
    {
        if (request is null)
        {
            return new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.InvalidRequest, "request is invalid JSON");
        }

        var invalid = BrokerRequestValidator.Validate(request, _clock.GetUtcNow());
        if (invalid is not null)
        {
            var code = request.ProtocolVersion == BrokerProtocol.CurrentVersion
                ? BrokerOutcomeCode.InvalidRequest
                : BrokerOutcomeCode.ProtocolMismatch;
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, code, invalid);
        }

        try
        {
            return _applyRequest(request);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Broker 用例失败：{RequestId} {Command} {ProcessName}", request.RequestId, request.Command, request.ProcessName);
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Failed, "broker use case failed");
        }
    }

    private NamedPipeServerStream CreatePipe() => CreatePipeFor(_pipeName, _expectedClientSid.Value);

    internal static NamedPipeServerStream CreatePipeFor(string pipeName, string expectedSid)
    {
        var security = BuildPipeSecurity(expectedSid);
        return NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            0,
            security,
            HandleInheritability.None);
    }

    /// <summary>
    /// 构造管道安全描述符：DACL 只授予指定客户端 SID 完全访问，不开放 Everyone / Users；
    /// 同用户中完整性进程的越权写入由连接后读取请求前的令牌提升 + High IL 校验拦截。
    /// </summary>
    internal static PipeSecurity BuildPipeSecurity(string expectedSid)
    {
        var security = new PipeSecurity();
        security.SetSecurityDescriptorSddlForm($"D:PAI(A;;GA;;;{expectedSid})", AccessControlSections.Access);
        return security;
    }

    private static string? ResolveClientSid(NamedPipeServerStream server)
    {
        string? sid = null;
        server.RunAsClient(() =>
        {
            using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            sid = identity?.User?.Value;
        });
        return sid;
    }

    private static bool IsClientElevatedHighIntegrity(NamedPipeServerStream server)
    {
        var elevated = false;
        var highIntegrity = false;
        server.RunAsClient(() =>
        {
            using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            if (identity is null)
            {
                return;
            }

            var token = identity.Token;

            var elevationBuffer = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                if (GetTokenInformation(token, TokenElevation, elevationBuffer, sizeof(int), out _))
                {
                    elevated = Marshal.ReadInt32(elevationBuffer) != 0;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(elevationBuffer);
            }

            GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out var labelSize);
            if (labelSize <= 0)
            {
                return;
            }

            var labelBuffer = Marshal.AllocHGlobal(labelSize);
            try
            {
                if (!GetTokenInformation(token, TokenIntegrityLevel, labelBuffer, labelSize, out labelSize))
                {
                    return;
                }

                var sidPointer = Marshal.ReadIntPtr(labelBuffer);
                if (sidPointer == IntPtr.Zero)
                {
                    return;
                }

                var labelSid = new SecurityIdentifier(sidPointer);
                var binary = new byte[labelSid.BinaryLength];
                labelSid.GetBinaryForm(binary, 0);
                var rid = BitConverter.ToUInt32(binary, binary.Length - sizeof(uint));
                highIntegrity = rid >= HighIntegrityRid;
            }
            finally
            {
                Marshal.FreeHGlobal(labelBuffer);
            }
        });

        return elevated && highIntegrity;
    }

    private static async Task<string?> ReadBoundedLineAsync(StreamReader reader, int maxBytes, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        var line = await reader.ReadLineAsync(cancellation.Token).ConfigureAwait(false);
        return line is not null && Encoding.UTF8.GetByteCount(line) <= maxBytes ? line : null;
    }

    private static async Task WriteResponseAsync(
        NamedPipeServerStream server,
        BrokerResponse response,
        CancellationToken cancellationToken)
    {
        using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(response, Json).AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        IntPtr tokenInformation,
        int tokenInformationLength,
        out int returnLength);
}
