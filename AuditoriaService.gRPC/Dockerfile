# AuditoriaService.gRPC/Dockerfile · se construye desde la RAÍZ del repositorio (context: ..),
# porque el contrato está en Protos/, compartido con el gateway.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Protos/ Protos/
COPY Comun/Comun.csproj Comun/
COPY AuditoriaService.gRPC/AuditoriaService.gRPC.csproj AuditoriaService.gRPC/
RUN dotnet restore AuditoriaService.gRPC/AuditoriaService.gRPC.csproj
COPY Comun/ Comun/
COPY AuditoriaService.gRPC/ AuditoriaService.gRPC/
RUN dotnet publish AuditoriaService.gRPC/AuditoriaService.gRPC.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 7006
ENTRYPOINT ["dotnet", "AuditoriaService.gRPC.dll"]
