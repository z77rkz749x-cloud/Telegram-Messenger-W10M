using Windows.ApplicationModel.Resources;

namespace Telegram.Api.Resources
{
    internal class AppResources
    {
        private static ResourceLoader resourceMan;

        internal AppResources()
        {
        }

        internal static ResourceLoader ResourceManager
        {
            get
            {
                if (ReferenceEquals(resourceMan, null))
                {
                    try
                    {
                        resourceMan = ResourceLoader.GetForViewIndependentUse("Telegram.Api.UWP/Resources");
                    }
                    catch
                    {
                        try
                        {
                            resourceMan = ResourceLoader.GetForViewIndependentUse();
                        }
                        catch
                        {
                            resourceMan = null;
                        }
                    }
                }

                return resourceMan;
            }
        }

        private static string SafeGet(string key, string fallback)
        {
            try
            {
                var value = ResourceManager != null ? ResourceManager.GetString(key) : null;
                return !string.IsNullOrEmpty(value) ? value : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        internal static string DeletedUser
        {
            get { return SafeGet("DeletedUser", "Deleted User"); }
        }

        internal static string EmptyUser
        {
            get { return SafeGet("EmptyUser", "Empty User"); }
        }

        internal static string SavedMessages
        {
            get { return SafeGet("SavedMessages", "Saved Messages"); }
        }
    }
}
