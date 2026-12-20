FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY TicketService/TicketService.csproj TicketService/
COPY TicketService/Protos TicketService/Protos
RUN dotnet restore TicketService/TicketService.csproj
COPY TicketService TicketService
RUN dotnet publish TicketService/TicketService.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:5002
EXPOSE 5002
USER $APP_UID
ENTRYPOINT ["dotnet", "TicketService.dll"]
