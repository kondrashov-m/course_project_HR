FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
ENV PostgresOnly=true
COPY Directory.Build.props ./
COPY Shared/ Shared/
RUN dotnet restore Shared/Shared.csproj
ARG SERVICE
COPY ${SERVICE}/ ${SERVICE}/
RUN dotnet publish "${SERVICE}/${SERVICE}.csproj" -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG SERVICE
ENV HR_ASSEMBLY=${SERVICE}.dll
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080
ENTRYPOINT ["sh", "-c", "exec dotnet \"$HR_ASSEMBLY\""]
