using RecruiterReply.Models;
using RecruiterReply.Repositories;
using RecruiterReply.Services;

namespace RecruiterReply.Extensions;

public static class CareerAgentServiceCollectionExtensions
{
    public static IServiceCollection AddCareerAgent(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CareerAgentOptions>(configuration.GetSection("CareerAgent"));
        services.AddScoped<ICareerAgentAccessService, CareerAgentAccessService>();
        services.AddScoped<ICareerAgentProfileRepository, CareerAgentProfileRepository>();
        return services;
    }
}
