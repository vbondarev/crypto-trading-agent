param([string[]]$Paths)
# The trusted base must recognise both sides of the #151 rename before restore.
$old = $Paths -ccontains 'src/Simulator.Web/Simulator.Web.csproj'
$new = $Paths -ccontains 'src/Simulator.Application/Simulator.Application.csproj'
if ($old -eq $new -or $Paths -cnotcontains 'src/Simulator.WebApi/Simulator.WebApi.csproj') {
    throw 'Missing or mixed simulator projects'
}
if ($new) {
    return @{ Library = 'Simulator.Application'; HostProject = 'Simulator.WebApi' }
}
return @{ Library = 'Simulator.WebApi'; HostProject = 'Simulator.Web' }
