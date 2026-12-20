using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

public static class Auth
{
    public static void AddScmAuth(this WebApplicationBuilder builder)
    {
        var key = builder.Configuration["JWT_KEY"] ?? throw new Exception("JWT_KEY is not set");
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
        {
            o.MapInboundClaims = false;
            o.TokenValidationParameters = new TokenValidationParameters
            {
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
                ValidIssuer = "scm-4018",
                ValidAudience = "scm-4018-api",
                RoleClaimType = "role",
                ClockSkew = TimeSpan.Zero
            };
        });
        builder.Services.AddAuthorization(o =>
            o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    }
}
