FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY BookingService/BookingService.csproj BookingService/
COPY TicketService/Protos TicketService/Protos
RUN dotnet restore BookingService/BookingService.csproj
COPY BookingService BookingService
RUN dotnet publish BookingService/BookingService.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:5001
EXPOSE 5001
USER $APP_UID
ENTRYPOINT ["dotnet", "BookingService.dll"]
