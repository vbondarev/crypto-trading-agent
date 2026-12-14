param([string[]]$Paths)
if ($Paths -cnotcontains 'src/Simulator.Application/Simulator.Application.csproj' -or
    $Paths -cnotcontains 'src/Simulator.WebApi/Simulator.WebApi.csproj' -or
    $Paths -ccontains 'src/Simulator.Web/Simulator.Web.csproj') {
    throw 'Missing or mixed simulator projects'
}
return @{ Library = 'Simulator.Application'; HostProject = 'Simulator.WebApi' }
