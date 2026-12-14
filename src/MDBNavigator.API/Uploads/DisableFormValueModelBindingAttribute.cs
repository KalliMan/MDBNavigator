using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace MDBNavigator.API.Uploads
{
    // For an action that reads a multipart body itself (CsvUploadReader). MVC creates its value providers before the
    // action filters run, and for a multipart request the form value provider reads the whole body (into memory, then
    // to disk) to do it, even when the action has no form parameter. Removing the form value providers leaves the body
    // untouched, so a guest's upload is refused by [RefuseGuests] before any of it is read, and a file is never spooled.
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    internal sealed class DisableFormValueModelBindingAttribute : Attribute, IResourceFilter
    {
        public void OnResourceExecuting(ResourceExecutingContext context)
        {
            context.ValueProviderFactories.RemoveType<FormValueProviderFactory>();
            context.ValueProviderFactories.RemoveType<FormFileValueProviderFactory>();
            context.ValueProviderFactories.RemoveType<JQueryFormValueProviderFactory>();
        }

        public void OnResourceExecuted(ResourceExecutedContext context)
        {
        }
    }
}
