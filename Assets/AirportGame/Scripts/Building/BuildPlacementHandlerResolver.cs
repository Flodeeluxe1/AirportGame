public static class BuildPlacementHandlerResolver
{
    public static IPlacementHandler Resolve(
        BuildableDefinition definition,
        SurfacePlacementHandler surfaceHandler,
        TaxiwayPlacementHandler taxiwayHandler,
        PipelinePlacementHandler pipelineHandler,
        AreaPlacementHandler areaHandler,
        WallMountedPlacementHandler wallMountedHandler,
        DoorPlacementHandler doorHandler,
        SingleEdgePlacementHandler singleEdgeHandler,
        EdgePlacementHandler edgeHandler,
        RoadPlacementHandler roadHandler,
        CellPlacementHandler cellHandler)
    {
        if (definition == null)
            return null;

        if (definition.canBePlacedOnSurface)
            return surfaceHandler;

        if (definition.category == BuildCategory.Taxiways)
            return taxiwayHandler;

        if (definition.category == BuildCategory.Pipelines)
            return pipelineHandler;

        if (definition.placementType == PlacementType.Area)
            return areaHandler;

        if (definition.placementType == PlacementType.Edge)
        {
            if (definition.isWallMounted)
                return wallMountedHandler;

            if (definition.requiresExistingWall)
                return doorHandler;

            if (definition.isSingleEdgePlacement)
                return singleEdgeHandler;

            return edgeHandler;
        }

        if (definition.category == BuildCategory.Roads)
            return roadHandler;

        return cellHandler;
    }
}
