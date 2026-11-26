FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/BuildingBlocks/Contracts/ src/BuildingBlocks/Contracts/
COPY src/Web/Hermes.Web/ src/Web/Hermes.Web/
RUN dotnet restore src/Web/Hermes.Web/Hermes.Web.csproj \
 && dotnet publish src/Web/Hermes.Web/Hermes.Web.csproj -c Release -o /app/publish --no-restore

FROM nginx:alpine AS final
COPY infrastructure/docker/nginx.web.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/publish/wwwroot /usr/share/nginx/html
EXPOSE 8080
