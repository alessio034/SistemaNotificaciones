# UserService.gRPC/Dockerfile · se construye desde la RAÍZ del repositorio (context: ..),
# porque el contrato está en Protos/, compartido con el gateway.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Protos/ Protos/
COPY Comun/Comun.csproj Comun/
COPY UserService.gRPC/UserService.gRPC.csproj UserService.gRPC/
RUN dotnet restore UserService.gRPC/UserService.gRPC.csproj
COPY Comun/ Comun/
COPY UserService.gRPC/ UserService.gRPC/
RUN dotnet publish UserService.gRPC/UserService.gRPC.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 7002
ENTRYPOINT ["dotnet", "UserService.gRPC.dll"]
