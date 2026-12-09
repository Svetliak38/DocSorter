using System.IO;
using DocSorter.Core;

namespace DocSorter.App.RegistryReview;

internal sealed record RegistryBatch(Evidence[] Documents, int Skipped)
{
    internal static RegistryBatch From(PipelineResult result)
    {
        var documents = new List<Evidence>();
        var seen = new HashSet<DocumentItem>();
        var skipped = 0;
        foreach (var item in result.Items)
        foreach (var document in item.Docs)
        {
            var type = document.Type switch
            {
                "smgs" => "СМГС",
                "konosament" => "Коносамент",
                _ => null
            };
            if (type is null || !seen.Add(document))
                continue;

            var container = document.Field("container").Trim();
            var number = document.Field("number").Trim();
            var page = document.Pages.FirstOrDefault();
            var cropCandidates = page?.ContainerCropCandidates ?? [];
            // Дубли не выбрасываем: сверка сама пометит их Duplicate, а не запишет.
            if (item.Status is ItemStatus.Error ||
                (container.Length == 0 && cropCandidates.Count == 0) || number.Length == 0)
            {
                skipped++;
                continue;
            }

            var source = page is null
                ? item.FileName
                : $"{Path.GetFileName(page.SourcePath)}, стр. {page.Index}";
            // У результата распознавания нет подтверждённого общего идентификатора сделки.
            documents.Add(new Evidence(container, "", type, number, source)
            {
                CropCandidates = cropCandidates,
                RetryCrop = page is null ? null : () => OcrService.RetryContainerCrop(page),
            });
        }
        return new RegistryBatch([.. documents], skipped);
    }
}
