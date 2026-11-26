FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY aspire/ aspire/
COPY src/ src/
RUN dotnet restore src/Workers/ExecutionWorker/Hermes.Worker.csproj \
 && dotnet publish src/Workers/ExecutionWorker/Hermes.Worker.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Hermes.Worker.dll"]
