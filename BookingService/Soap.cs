using CoreWCF;
using CoreWCF.Configuration;
using CoreWCF.Description;
using System.Runtime.Serialization;
using TicketContracts;
using RpcException = Grpc.Core.RpcException;
using GrpcStatusCode = Grpc.Core.StatusCode;

// ---- Setup: two small methods called from Program.cs ----
public static class SoapSetup
{
    // Registers CoreWCF and the WSDL (metadata) support.
    public static WebApplicationBuilder AddScmSoap(this WebApplicationBuilder builder)
    {
        builder.Services.AddServiceModelServices();
        builder.Services.AddTransient<AvailabilityService>();
        builder.Services.AddServiceModelMetadata();
        builder.Services.AddSingleton<IServiceBehavior, UseRequestHeadersForMetadataAddressBehavior>();
        return builder;
    }

    // Publishes the SOAP endpoint at /soap. The WSDL is served at /soap?wsdl.
    public static WebApplication UseScmSoap(this WebApplication app)
    {
        app.UseServiceModel(serviceBuilder =>
        {
            serviceBuilder.AddService<AvailabilityService>();
            // BasicHttpBinding = SOAP 1.1 over HTTP
            serviceBuilder.AddServiceEndpoint<AvailabilityService, IAvailabilityService>(new BasicHttpBinding(), "/soap");
            var metadata = app.Services.GetRequiredService<ServiceMetadataBehavior>();
            metadata.HttpGetEnabled = true;   // lets clients download the WSDL
        });
        return app;
    }
}

// ---- The contract (this is what the WSDL describes) ----
[ServiceContract(Namespace = "urn:scm-4018")]
public interface IAvailabilityService
{
    [OperationContract(Name = "GetAvailability",
        Action = "urn:scm-4018:GetAvailability",
        ReplyAction = "urn:scm-4018:GetAvailabilityResponse")]
    Task<AvailabilityResult> GetAvailabilityAsync(string resourceId);
}

[DataContract(Namespace = "urn:scm-4018")]
public class AvailabilityResult
{
    [DataMember(Order = 1)] public string ResourceId { get; set; } = "";
    [DataMember(Order = 2)] public int Remaining { get; set; }
}

// ---- The implementation: read-only, asks Service B over gRPC ----

public class AvailabilityService : IAvailabilityService
{
    private readonly Tickets.TicketsClient _tickets;
    public AvailabilityService(Tickets.TicketsClient tickets) => _tickets = tickets;

    public async Task<AvailabilityResult> GetAvailabilityAsync(string resourceId)
    {
        if (string.IsNullOrWhiteSpace(resourceId))
            throw ClientFault("resourceId is required");

        try
        {
            var reply = await _tickets.GetAvailabilityAsync(
                new ResourceRequest { ResourceId = resourceId },
                deadline: DateTime.UtcNow.AddSeconds(3));
            return new AvailabilityResult { ResourceId = reply.ResourceId, Remaining = reply.Remaining };
        }
        catch (RpcException e) when (e.StatusCode is GrpcStatusCode.NotFound or GrpcStatusCode.InvalidArgument)
        {
            // Caller's mistake -> SOAP Fault, code "Client"
            throw ClientFault($"Unknown resource '{resourceId}'");
        }
        catch (RpcException)
        {
            // Service B is down or failing -> SOAP Fault, code "Server"
            throw new FaultException(new FaultReason("Capacity service unavailable"),
                FaultCode.CreateReceiverFaultCode(null));
        }
    }

    private static FaultException ClientFault(string reason) =>
        new FaultException(new FaultReason(reason), FaultCode.CreateSenderFaultCode(null));
}
