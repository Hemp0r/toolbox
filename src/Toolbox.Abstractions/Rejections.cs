using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Toolbox.Abstractions;

/// <summary>Macht aus einer <see cref="RejectedException"/> Problem Details, im Kern und in Modulprozessen gleich.</summary>
public static class Rejections
{
    public static TBuilder AnswerRejections<TBuilder>(this TBuilder routes) where TBuilder : IEndpointConventionBuilder
        => routes.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (RejectedException ex)
            {
                return ex.ToProblem();
            }
        });

    // "detail" auch mit Feld: Nur das lesen KI-Agenten und Modulseiten.
    public static IResult ToProblem(this RejectedException ex) => ex.Field is { } field
        ? Results.ValidationProblem(
            new Dictionary<string, string[]> { [field] = [ex.Message] }, detail: ex.Message, statusCode: ex.Status)
        : Results.Problem(detail: ex.Message, statusCode: ex.Status);
}
