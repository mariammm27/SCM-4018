using TicketService.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddGrpc();
builder.Services.AddSingleton<TicketsService>();

var app = builder.Build();
app.MapGrpcService<TicketsService>();
app.Run();
