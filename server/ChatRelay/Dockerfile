# The Crew chat relay. Build from the repository's root (it shares one file with Crew):
#   docker build -f server/ChatRelay/Dockerfile -t crew-chat-relay .
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Crew.Core/Teams/ChatRelayWire.cs src/Crew.Core/Teams/
COPY server/ChatRelay/ChatRelay.csproj server/ChatRelay/
RUN dotnet restore server/ChatRelay/ChatRelay.csproj
COPY server/ChatRelay/ server/ChatRelay/
RUN dotnet publish server/ChatRelay/ChatRelay.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app ./
# Plain HTTP inside; HTTPS comes from the proxy or tunnel in front (README.md).
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "ChatRelay.dll"]
