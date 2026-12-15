using RecruiterReply.Models;
using RecruiterReply.Services;

namespace RecruiterReply.Extensions;

public static class SupportAgentServiceCollectionExtensions
{
    public static IServiceCollection AddSupportAgent(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SupportAgentOptions>(configuration.GetSection("SupportAgent"));
        services.AddSingleton(_ => SupportDraftAgent.LoadEmbeddedKnowledge());
        services.AddSingleton<ISupportDraftAgent, SupportDraftAgent>();
        return services;
    }
}
