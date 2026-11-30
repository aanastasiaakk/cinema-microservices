using Cinema.Infra.Keycloak;
using Pulumi;

// pulumi preview → pulumi up → pulumi stack output → pulumi destroy
return await Deployment.RunAsync<CinemaRealmStack>();
