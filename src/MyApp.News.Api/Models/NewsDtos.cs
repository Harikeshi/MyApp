using System.ComponentModel.DataAnnotations;
using MyApp.Application.News;

namespace MyApp.NewsApi.Models;

// Модели ЗАПРОСОВ лежат рядом с эндпоинтами. Ответы лежат в MyApp.Application.News.

public record AddCommentRequest
{
    [Required, StringLength(CommentRules.MaxLength, MinimumLength = 1)]
    public string Text { get; init; } = "";
}
