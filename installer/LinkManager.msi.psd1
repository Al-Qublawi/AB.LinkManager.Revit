# AB Link Manager - what its .msi installs and where. Built by build\build-installer.ps1 through the
# AB Adv Tools kit (shared\ABAdvTools\msi\New-AdvToolsMsi.ps1); the kit README documents every key.
@{
    # Keys the installer's registry state. Never rename.
    Id          = 'LinkManager'
    Name        = 'AB Link Manager'
    FileName    = 'AB.LinkManager'
    Repository  = 'AB.LinkManager.Revit'

    # The UpgradeCode of Zhequan Zhang's BIM Link Manager 1.x installer (WiX, per user). Reusing it makes
    # this package upgrade a 1.x install in place - one product, one ribbon button, never both.
    # Constant for the life of the product - never change it.
    UpgradeCode = 'B5835C9F-76E3-4F14-8C5B-5EA8CFBA854A'

    Description = 'Link Autodesk Construction Cloud models into Revit in batches - each on its own workset from a naming pattern you choose - and manage every link in one place: reload, Reload From ACC for many links at once, unload, workset, pin, overlay or attachment. Save link sets as presets and apply them to other models. Uses your own Autodesk sign-in in Revit; nothing is stored. Based on BIM Link Manager by Zhequan Zhang (MIT).'
    NextSteps   = 'Start Revit, open a project and press Link Manager on the AB Adv Tools tab. If BIM Link Manager 1.x was installed, it has been replaced.'
    RemovedText = 'AB Link Manager has been removed. Your models keep every link it made; your settings and presets are kept.'
    Icon        = 'product.ico'

    # Only me by default: no administrator rights needed, which is what most company PCs allow.
    # (BIM Link Manager 1.x installed per user, so Only me is also what upgrades it.)
    Scope        = 'UserOrMachine'
    DefaultScope = 'User'
    ScopeNote    = 'Only me installs into your own profile and needs no administrator rights - and replaces BIM Link Manager 1.x if it is installed. Everyone installs for all users into ProgramData and needs administrator rights.'

    RevitAddin = @{
        ManifestFileName  = 'AB.LinkManager.addin'
        FolderName        = 'ABLinkManager'
        AssemblyFileName  = 'AB.LinkManager.Addin.dll'
        AddInName         = 'AB Link Manager'
        FullClassName     = 'AB.LinkManager.Addin.App'
        # Revit keys the registration off this id. Never change it.
        AddInId           = '8fad3bdb-b306-4718-8fc9-c7bedf65b584'
        VendorId          = 'ABLOTFY'
        VendorDescription = 'Abdullah Lotfy - https://www.linkedin.com/in/abdullahalqublawi/ (based on BIM Link Manager by Zhequan Zhang)'
        # Revit reads only its own year folder, so every build is ticked, installed or not:
        # one package serves a team on mixed versions, including a Revit installed later.
        Releases          = 'AllBuilt'
    }
}
