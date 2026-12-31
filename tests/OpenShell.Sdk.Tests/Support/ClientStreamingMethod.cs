// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using Grpc.Core;
using Wire = Openshell.V1;

namespace OpenShell.Tests.Support;

/// <summary>
/// A client-streaming method that exists only in tests. The SDK's call invokers must handle every kind of call, but the
/// only client-streaming RPC of the gateway (<c>PushSandboxLogs</c>) is deprecated.
/// </summary>
internal static class ClientStreamingMethod
{
    public const string Name = "Upload";

    private static readonly Method<Wire.HealthRequest, Wire.HealthResponse> Upload = new(
        MethodType.ClientStreaming,
        "svc",
        Name,
        Marshallers.Create(_ => [], _ => new Wire.HealthRequest()),
        Marshallers.Create(_ => [], _ => new Wire.HealthResponse()));

    /// <summary>Registers a handler for the method that answers with an empty response.</summary>
    public static FakeCallInvoker WithUpload(this FakeCallInvoker invoker) =>
        invoker.ClientStream<Wire.HealthRequest, Wire.HealthResponse>(Name, _ => new Wire.HealthResponse());

    /// <summary>Starts a call of the method.</summary>
    public static AsyncClientStreamingCall<Wire.HealthRequest, Wire.HealthResponse> StartUpload(this CallInvoker invoker) =>
        invoker.AsyncClientStreamingCall(Upload, null, new CallOptions());
}
