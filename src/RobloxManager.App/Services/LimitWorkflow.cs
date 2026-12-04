using RobloxManager.App.ViewModels;
using RobloxManager.Core.Models;

namespace RobloxManager.App.Services;

/// <summary>UI flow for applying limits: handles confirmations and reports the real per-operation outcome.</summary>
public sealed class LimitWorkflow(InstanceService instances, DialogService dialogs, ToastService toasts)
{
    public async Task<LimitApplyResult?> ApplyAsync(InstanceItemViewModel item, ResourceLimitRequest request, long? profileId)
    {
        if (request.IsEmpty)
        {
            return await RemoveAsync(item);
        }

        var result = await instances.ApplyLimitsAsync(item, request, profileId);
        if (result.ConfirmationRequired is { } question)
        {
            if (!dialogs.Confirm("Confirmar límite de memoria", question, "Aplicar igualmente", danger: true))
            {
                toasts.Show("Cancelado", "No se aplicó ningún cambio.", ToastKind.Info, 3);
                return null;
            }

            result = await instances.ApplyLimitsAsync(item, request with { AllowBelowCurrentUsage = true }, profileId);
        }

        Report(item, result, "Límites aplicados");
        return result;
    }

    public async Task<LimitApplyResult> RemoveAsync(InstanceItemViewModel item)
    {
        var result = await instances.RemoveLimitsAsync(item);
        Report(item, result, "Límites eliminados");
        return result;
    }

    private void Report(InstanceItemViewModel item, LimitApplyResult result, string successTitle)
    {
        if (result.Success)
        {
            toasts.Show(successTitle, $"{item.DisplayName} (PID {item.Pid}) — verificado con Windows.", ToastKind.Success);
        }
        else if (result.PartialSuccess)
        {
            toasts.Show("Aplicado parcialmente", "Algunas operaciones fallaron. Revisa el detalle en la tarjeta.", ToastKind.Warning, 8);
        }
        else
        {
            var firstError = result.Operations.FirstOrDefault(o => !o.Success);
            toasts.Show("No se pudo aplicar", firstError?.Message ?? "Error desconocido.", ToastKind.Error, 10);
        }
    }
}
