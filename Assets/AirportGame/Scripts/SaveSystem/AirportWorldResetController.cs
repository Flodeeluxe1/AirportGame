using System.Collections.Generic;
using UnityEngine;

public class AirportWorldResetController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("Building and Grid")]
    [SerializeField] private BuildController buildController;
    [SerializeField] private BuildCatalog buildCatalog;
    [SerializeField] private GridOccupancy gridOccupancy;
    [SerializeField] private EdgeOccupancy edgeOccupancy;
    [SerializeField] private GridSurface gridSurface;

    [Header("Roads")]
    [SerializeField] private RoadNetwork roadNetwork;
    [SerializeField] private RoadTilemapController roadTilemapController;
    [SerializeField] private RoadModuleRuleManager roadModuleRuleManager;

    [Header("Taxiways")]
    [SerializeField] private TaxiwayNetwork taxiwayNetwork;
    [SerializeField] private TaxiwayTilemapController taxiwayTilemapController;
    [SerializeField] private TaxiwayPrefabRuleManager taxiwayPrefabRuleManager;

    [Header("Foundation")]
    [SerializeField] private FoundationTilemapController foundationTilemapController;
    [SerializeField] private FloorFinishRenderer floorFinishRenderer;
    [SerializeField] private WallFinishRenderer wallFinishRenderer;

    [Header("Tarmac")]
    [SerializeField] private TarmacTilemapController tarmacTilemapController;
    [SerializeField] private TarmacPedestrianTilemapController pedestrianTarmacTilemapController;

    [Header("Game Time")]
    [SerializeField] private GameTimeManager gameTimeManager;

    [Header("Economy")]
    [SerializeField] private AirportEconomyManager economyManager;

    [Header("Flight Schedule")]
    [SerializeField] private FlightManagementUIController flightManagementUIController;

    [Header("Room Assignments")]
    [SerializeField] private RoomPurposeController roomPurposeController;
    [SerializeField] private RoomDetectionController roomDetectionController;

    [Header("Pipelines")]
    [SerializeField] private PipelinePrefabRuleManager pipelinePrefabRuleManager;
    [SerializeField] private PipelineNetworkManager pipelineNetworkManager;

    [ContextMenu("TEST - Reset Airport Layout")]
    private void TestResetAirportLayout()
    {
        ResetAirportLayout();
    }

    [ContextMenu("TEST - Save Airport To Slot 1")]
    private void TestSaveSlot1()
    {
        TrySaveSlot(1, "Test Airport");
    }

    [ContextMenu("TEST - Validate Load From Slot 1")]
    private void TestValidateLoadSlot1()
    {
        TryValidateLoadSlot(1);
    }

    [ContextMenu("TEST - Restore Airport From Slot 1")]
    private void TestRestoreBuildingsAndFoundationsSlot1()
    {
        TryRestoreBuildingsAndFoundations(1);
    }

    /// <summary>
    /// Removes the current airport layout and clears room-purpose
    /// assignments. Does not reset the game clock, economy, active
    /// flight schedule, or delete any save files.
    /// </summary>
    public bool ResetAirportLayout()
    {
        if (!ValidateReferences())
            return false;

        ResolveRoomPurposeReferences();

        if (roomPurposeController != null)
            roomPurposeController.ClearAssignments();

        buildController.CancelBuilding();

        ZoneManager zoneManagerForReset =
            FindAnyObjectByType<ZoneManager>();
        if (zoneManagerForReset != null)
            zoneManagerForReset.ClearAllZones();

        if (floorFinishRenderer == null)
            floorFinishRenderer = FindAnyObjectByType<FloorFinishRenderer>();

        if (floorFinishRenderer != null)
            floorFinishRenderer.ClearAllFinishes();

        PlacedBuilding[] placedBuildings =
            FindObjectsByType<PlacedBuilding>(
                FindObjectsInactive.Include);

        foreach (PlacedBuilding placedBuilding in placedBuildings)
        {
            if (placedBuilding != null)
                Destroy(placedBuilding.gameObject);
        }

        gridOccupancy.Clear();
        edgeOccupancy.Clear();
        gridSurface.ResetAllSurfaces();

        roadNetwork.Clear();

        if (roadTilemapController != null)
            roadTilemapController.ClearAllRoadTiles();

        roadModuleRuleManager.ClearAllRoadModules();

        taxiwayNetwork.Clear();

        ResolvePipelineReferences();

        if (pipelinePrefabRuleManager != null)
            pipelinePrefabRuleManager.ClearAllPipes();

        if (pipelineNetworkManager != null)
            pipelineNetworkManager.ClearNetworksForWorldReset();

        // Clear legacy tile visuals as well as prefab visual registrations.
        if (taxiwayTilemapController != null)
            taxiwayTilemapController.ClearAllTaxiwayTiles();

        taxiwayPrefabRuleManager.ClearAllTaxiwayAreas();

        foundationTilemapController.RefreshFromGridSurface();

        if (tarmacTilemapController != null)
            tarmacTilemapController.RefreshFromGridSurface();
        if (pedestrianTarmacTilemapController == null)
            pedestrianTarmacTilemapController = FindAnyObjectByType<TarmacPedestrianTilemapController>();
        if (pedestrianTarmacTilemapController != null)
            pedestrianTarmacTilemapController.RefreshFromGridSurface();

        if (roomDetectionController != null)
            roomDetectionController.RefreshRooms();

        Log(
            "AirportWorldResetController: Airport layout reset.");

        return true;
    }

    /// <summary>
    /// Starts a fresh airport with an empty layout, cleared active
    /// flight schedule and room assignments, reset clock, and new-game
    /// starting balance. Existing airport save slots remain untouched.
    /// </summary>
    public bool StartNewGame()
    {
        if (!ValidateReferences())
            return false;

        if (!EnsureFlightManagementController())
            return false;

        if (!EnsureEconomyManager())
            return false;

        if (!ResetAirportLayout())
            return false;

        flightManagementUIController.ClearActiveSchedule();

        AirlineContractFlightIntegration contractFlightIntegration =
            FindAnyObjectByType<AirlineContractFlightIntegration>();
        if (contractFlightIntegration != null)
            contractFlightIntegration.ResetContractFlightsForNewGame();

        AirlineContractPerformanceTracker contractPerformanceTracker =
            FindAnyObjectByType<AirlineContractPerformanceTracker>();
        if (contractPerformanceTracker != null)
            contractPerformanceTracker.ResetForNewGame();

        AirlineContractOfferManager contractOfferManager =
            FindAnyObjectByType<AirlineContractOfferManager>();
        if (contractOfferManager != null)
            contractOfferManager.ResetForNewGame();

        gameTimeManager.ResetToStartTime();
        economyManager.InitializeNewGame();

        Log(
            "AirportWorldResetController: New game initialized. " +
            "Airport layout, room assignments, and active flight schedule " +
            "cleared; game clock reset; starting balance granted. " +
            "Existing saves were preserved.");

        return true;
    }

    private bool ValidateReferences()
    {
        if (roadModuleRuleManager == null)
        {
            roadModuleRuleManager =
                FindAnyObjectByType<RoadModuleRuleManager>();
        }

        if (taxiwayPrefabRuleManager == null)
        {
            taxiwayPrefabRuleManager =
                FindAnyObjectByType<TaxiwayPrefabRuleManager>();
        }

        ResolvePipelineReferences();

        if (buildController == null ||
            gridOccupancy == null ||
            edgeOccupancy == null ||
            gridSurface == null ||
            roadNetwork == null ||
            roadModuleRuleManager == null ||
            taxiwayNetwork == null ||
            taxiwayPrefabRuleManager == null ||
            foundationTilemapController == null ||
            gameTimeManager == null)
        {
            LogError(
                "AirportWorldResetController: One or more required " +
                "references are missing. Assign all references in the Inspector.");

            return false;
        }

        return true;
    }

    private void ResolvePipelineReferences()
    {
        if (pipelinePrefabRuleManager == null)
            pipelinePrefabRuleManager =
                FindAnyObjectByType<PipelinePrefabRuleManager>();

        if (pipelineNetworkManager == null)
            pipelineNetworkManager =
                FindAnyObjectByType<PipelineNetworkManager>();
    }

    private void ResolveRoomPurposeReferences()
    {
        if (roomPurposeController == null)
        {
            roomPurposeController =
                FindAnyObjectByType<RoomPurposeController>();
        }

        if (roomDetectionController == null)
        {
            roomDetectionController =
                FindAnyObjectByType<RoomDetectionController>();
        }
    }

    private bool EnsureFlightManagementController()
    {
        if (flightManagementUIController == null)
        {
            flightManagementUIController =
                FindAnyObjectByType<FlightManagementUIController>();
        }

        if (flightManagementUIController == null)
        {
            LogError(
                "AirportWorldResetController: FlightManagementUIController " +
                "was not found. Assign it in the Inspector before saving, " +
                "loading, or starting a new game.");

            return false;
        }

        return true;
    }

    private bool EnsureEconomyManager()
    {
        if (economyManager == null)
        {
            economyManager =
                FindAnyObjectByType<AirportEconomyManager>();
        }

        if (economyManager == null)
        {
            LogError(
                "AirportWorldResetController: AirportEconomyManager " +
                "was not found. Assign it in the Inspector before " +
                "starting a new game, saving, or loading an airport.");

            return false;
        }

        return true;
    }

    /// <summary>
    /// Saves the airport layout, roads, taxiway network and placement areas,
    /// game time, simulation speed, economy balance, object transforms,
    /// boundary ownership, flight schedule, and room-purpose assignments.
    /// </summary>
    public bool TrySaveSlot(int slot, string saveName)
    {
        if (!ValidateReferences())
            return false;

        if (!EnsureFlightManagementController())
            return false;

        if (!EnsureEconomyManager())
            return false;

        ResolveRoomPurposeReferences();

        if (floorFinishRenderer == null)
            floorFinishRenderer = FindAnyObjectByType<FloorFinishRenderer>();

        if (floorFinishRenderer == null)
        {
            LogWarning(
                "AirportWorldResetController: FloorFinishRenderer was not found. " +
                "The save will contain no floor finish data.");
        }

        AirportManagementController airportManagementController =
            AirportManagementController.Instance != null
                ? AirportManagementController.Instance
                : FindAnyObjectByType<AirportManagementController>();

        AirportSaveData data = new AirportSaveData
        {
            saveName = string.IsNullOrWhiteSpace(saveName)
                ? $"Save Slot {slot}"
                : saveName,

            gameTimeSeconds = gameTimeManager.GetGameTimeSeconds(),
            gameDay = gameTimeManager.CurrentDay,
            gameSpeedMultiplier = gameTimeManager.CurrentSpeedMultiplier,
            balance = economyManager.Balance,
            financialTransactions = economyManager.GetTransactionsForSave(),
            hasCustomAirportFees = airportManagementController != null,
            airportFeeSettings = airportManagementController != null
                ? airportManagementController.GetCustomFeeSettingsForSave()
                : null,

            hasSavedAirportSecurity =
                FindAnyObjectByType<AirportSecurityManager>() != null,
            airportSecurityLevel =
                FindAnyObjectByType<AirportSecurityManager>() != null
                    ? Mathf.Clamp(
                        FindAnyObjectByType<AirportSecurityManager>().GetAirportSecurity(),
                        0,
                        1)
                    : 0,

            flightSchedule =
                flightManagementUIController.GetScheduleForAirportSave(),

            roomPurposeAssignments =
                roomPurposeController != null
                    ? roomPurposeController.GetAssignmentsForSave()
                    : new List<RoomPurposeAssignmentSaveData>(),

            // Save original placement rectangles so prefab visuals
            // can be reconstructed with the same junction and merge rules.
            taxiwayAreas =
                taxiwayPrefabRuleManager.GetPlacementAreasForSave(),

            floorFinishCells = floorFinishRenderer != null
                ? floorFinishRenderer.GetSaveData()
                : new List<FloorFinishCellSaveData>()
        };

        ZoneManager zoneManagerForSave =
            FindAnyObjectByType<ZoneManager>();
        if (zoneManagerForSave != null)
        {
            foreach (ZoneData zone in zoneManagerForSave.Zones)
            {
                if (zone == null)
                    continue;

                ZoneSaveData savedZone = new ZoneSaveData
                {
                    id = zone.Id,
                    type = zone.Type,
                    cells = new List<Vector2Int>()
                };

                zone.CopyOccupiedCellsTo(savedZone.cells);
                data.zones.Add(savedZone);
            }
        }

        AirlineContractOfferManager airlineContractManager =
            FindAnyObjectByType<AirlineContractOfferManager>();
        AirlineContractPerformanceTracker airlinePerformanceTracker =
            FindAnyObjectByType<AirlineContractPerformanceTracker>();

        if (airlineContractManager != null)
        {
            data.airlineManagement = airlineContractManager.GetSaveData();
            data.hasAirlineManagementData = true;
        }

        if (airlinePerformanceTracker != null)
        {
            if (data.airlineManagement == null)
                data.airlineManagement = new AirlineManagementSaveData();

            data.airlineManagement.relationships =
                airlinePerformanceTracker.GetRelationshipsForSave();
            data.hasAirlineManagementData = true;
        }

        PlacedBuilding[] buildings =
            FindObjectsByType<PlacedBuilding>(
                FindObjectsInactive.Include);

        foreach (PlacedBuilding building in buildings)
        {
            if (building == null || building.Definition == null)
                continue;

            string definitionId = building.Definition.id;

            if (string.IsNullOrWhiteSpace(definitionId))
            {
                LogError(
                    $"Cannot save '{building.name}': its " +
                    "BuildableDefinition has no ID.");

                return false;
            }

            PlacedBuildingSaveData savedBuilding = new PlacedBuildingSaveData
            {
                definitionId = definitionId,
                isSurfacePlaced = building.IsSurfacePlaced,
                instanceId = building.InstanceId,
                wallInnerFinishId = building.GetComponent<WallFinishSurface>() != null
                    ? building.GetComponent<WallFinishSurface>().InnerFinishId
                    : "",
                wallOuterFinishId = building.GetComponent<WallFinishSurface>() != null
                    ? building.GetComponent<WallFinishSurface>().OuterFinishId
                    : "",
                supportingSurfaceInstanceId =
                    building.SupportingSurface != null
                        ? building.SupportingSurface.InstanceId
                        : "",

                originX = building.Origin.x,
                originZ = building.Origin.y,
                width = building.Width,
                depth = building.Depth,
                rotation = building.Rotation,

                isEdgeBuilding = building.IsEdgeBuilding,
                edgeLength = building.EdgeLength,
                edgeDirection = (int)building.EdgeDirection,

                hasWorldTransform = true,

                positionX = building.transform.position.x,
                positionY = building.transform.position.y,
                positionZ = building.transform.position.z,

                rotationX = building.transform.rotation.x,
                rotationY = building.transform.rotation.y,
                rotationZ = building.transform.rotation.z,
                rotationW = building.transform.rotation.w,

                scaleX = building.transform.localScale.x,
                scaleY = building.transform.localScale.y,
                scaleZ = building.transform.localScale.z
            };

            savedBuilding.assignedAircraftGateIds =
                new List<string>(building.AssignedAircraftGateIds);

            savedBuilding.passengerBusAircraftGateIds =
                new List<string>();

            foreach (string gateId in building.AssignedAircraftGateIds)
            {
                if (building.UsesPassengerBusForAircraftGate(gateId))
                    savedBuilding.passengerBusAircraftGateIds.Add(gateId);
            }

            CargoTugLotSpawner cargoTugLot =
                building.GetComponent<CargoTugLotSpawner>();

            if (cargoTugLot != null)
            {
                savedBuilding.purchasedCargoTrailerSlots =
                    cargoTugLot.GetPurchasedTrailerSlotsForSave();
            }

            HobbyAircraftParkingSpot parkingSpot =
                building.GetComponent<HobbyAircraftParkingSpot>();

            if (parkingSpot != null)
            {
                savedBuilding.hasFlightSchoolParkingDesignation = true;
                savedBuilding.reservedForFlightSchool =
                    parkingSpot.ReservedForFlightSchool;
            }

            FoundationBoundaryOwnership boundaryOwnership =
                building.GetComponent<FoundationBoundaryOwnership>();

            DoorAccessController doorAccess =
                building.GetComponent<DoorAccessController>();

            if (doorAccess != null)
            {
                savedBuilding.hasSavedDoorAccessSettings = true;
                savedBuilding.doorHasNoAccess = doorAccess.NoAccess;
                savedBuilding.doorIsOneWay = doorAccess.OneWay;
                savedBuilding.doorDirectionInverted = doorAccess.InvertDirection;

                IReadOnlyList<AccessGroup> allowedGroups =
                    doorAccess.AllowedGroups;

                for (int i = 0; i < allowedGroups.Count; i++)
                {
                    AccessGroup group = allowedGroups[i];

                    if (group != null && !string.IsNullOrWhiteSpace(group.name))
                        savedBuilding.allowedDoorAccessGroupIds.Add(group.name);
                }
            }

            if (boundaryOwnership != null)
            {
                boundaryOwnership.Initialize(edgeOccupancy);

                savedBuilding.boundaryOwnershipId =
                    boundaryOwnership.OwnershipId;

                savedBuilding.boundaryOwnerIds =
                    new List<string>(boundaryOwnership.SavedOwnerIds);
            }

            if (building.Definition.placementType == PlacementType.Area)
            {
                savedBuilding.hasCustomFoundationFootprint = true;

                for (int x = 0; x < building.Width; x++)
                {
                    for (int z = 0; z < building.Depth; z++)
                    {
                        Vector2Int cell =
                            building.Origin + new Vector2Int(x, z);

                        if (gridSurface.IsSurfaceOwner(
                                cell,
                                building.gameObject))
                        {
                            savedBuilding.foundationCells.Add(cell);
                        }
                    }
                }
            }

            data.placedBuildings.Add(savedBuilding);
        }

        data.roadCells = roadNetwork.GetSaveData();
        data.taxiwayCells = taxiwayNetwork.GetSaveData();

        ResolvePipelineReferences();

        if (pipelinePrefabRuleManager != null)
            data.pipelineCells =
                new List<Vector2Int>(pipelinePrefabRuleManager.PipeCells);

        if (pipelineNetworkManager != null)
        {
            pipelineNetworkManager.RebuildNetworks();
            data.pipelineNetworks = pipelineNetworkManager.GetSaveData();
        }

        data.EnsureCollections();

        if (!AirportSaveFileStore.TrySave(
                slot,
                data,
                out string error))
        {
            LogError(
                $"AirportWorldResetController: Save failed for slot " +
                $"{slot}. {error}");

            return false;
        }

        Log(
            $"AirportWorldResetController: Saved slot {slot}. " +
            $"Buildings: {data.placedBuildings.Count}, " +
            $"Road cells: {data.roadCells.Count}, " +
            $"Taxiway cells: {data.taxiwayCells.Count}, " +
            $"Taxiway placement areas: {data.taxiwayAreas.Count}, " +
            $"Scheduled flights: {data.flightSchedule.Count}, " +
            $"Room assignments: {data.roomPurposeAssignments.Count}, " +
            $"Balance: ${data.balance:N0}.");

        return true;
    }

    /// <summary>
    /// Validates a save slot without changing the current airport.
    /// </summary>
    public bool TryValidateLoadSlot(int slot)
    {
        if (!ValidateReferences())
            return false;

        if (!ValidateBuildCatalog())
            return false;

        if (!AirportSaveFileStore.TryLoad(
                slot,
                out AirportSaveData data,
                out string error))
        {
            LogError(
                $"Could not read save slot {slot}: {error}");

            return false;
        }

        data.EnsureCollections();

        if (!ValidateSavedDefinitions(data, false))
            return false;

        Log(
            $"Save slot {slot} passed validation. " +
            $"Buildings: {data.placedBuildings.Count}, " +
            $"Road cells: {data.roadCells.Count}, " +
            $"Taxiway cells: {data.taxiwayCells.Count}, " +
            $"Taxiway placement areas: {data.taxiwayAreas.Count}, " +
            $"Scheduled flights: {data.flightSchedule.Count}, " +
            $"Room assignments: {data.roomPurposeAssignments.Count}, " +
            $"Balance: ${data.balance:N0}. " +
            "The airport has not been changed.");

        return true;
    }

    /// <summary>
    /// Replaces the current airport layout and restores buildings,
    /// foundations, tarmac, boundary ownership, roads, taxiway network
    /// and prefab visuals, room assignments, time, economy, and flight schedule.
    /// </summary>
    public bool TryRestoreBuildingsAndFoundations(int slot)
    {
        if (!ValidateReferences())
            return false;

        if (!ValidateBuildCatalog())
            return false;

        if (!EnsureFlightManagementController())
            return false;

        if (!EnsureEconomyManager())
            return false;

        if (!AirportSaveFileStore.TryLoad(
                slot,
                out AirportSaveData data,
                out string error))
        {
            LogError(
                $"Could not load slot {slot}: {error}. " +
                "The current airport has not been changed.");

            return false;
        }

        data.EnsureCollections();

        if (!ValidateSavedDefinitions(data, true))
            return false;

        Dictionary<string, AccessGroup> accessGroupsById =
            BuildAccessGroupLookup();

        if (!ValidateSavedDoorAccessGroups(data, accessGroupsById))
            return false;

        if (!ValidateSavedZones(data))
            return false;

        if (data.taxiwayCells.Count > 0 &&
            data.taxiwayAreas.Count == 0)
        {
            LogWarning(
                $"AirportWorldResetController: Save slot {slot} contains " +
                "taxiway cells but no saved taxiway placement areas. " +
                "The logical taxiway network can be restored, but the " +
                "original prefab layout cannot be reconstructed exactly. " +
                "Save the airport again after placing taxiways with the " +
                "updated save system.");
        }

        if (!ResetAirportLayout())
            return false;

        int restoredBuildings = 0;
        int restoredFoundations = 0;
        int restoredTarmacAreas = 0;
        int restoredPedestrianTarmacAreas = 0;
        int restoredEdges = 0;
        int restoredRoadCells = 0;
        int restoredTaxiwayCells = 0;
        int restoredCenterlineCells = 0;

        List<FoundationBoundaryOwnership> restoredOwnershipComponents =
            new List<FoundationBoundaryOwnership>();

        Dictionary<string, PlacedBuilding> restoredBuildingsById =
            new Dictionary<string, PlacedBuilding>();

        List<KeyValuePair<PlacedBuilding, string>> pendingSurfaceParents =
            new List<KeyValuePair<PlacedBuilding, string>>();

        List<KeyValuePair<PlacedBuilding, PlacedBuildingSaveData>> pendingWallFinishes =
            new List<KeyValuePair<PlacedBuilding, PlacedBuildingSaveData>>();

        // 1. Restore placed objects and logical grid/edge occupancy.
        foreach (PlacedBuildingSaveData saved in data.placedBuildings)
        {
            BuildableDefinition definition =
                FindDefinition(saved.definitionId);

            if (definition == null || definition.prefab == null)
            {
                LogError(
                    $"Cannot restore definition '{saved.definitionId}'.");

                return false;
            }

            Vector3 position = new Vector3(
                saved.positionX,
                saved.positionY,
                saved.positionZ);

            Quaternion rotation = new Quaternion(
                saved.rotationX,
                saved.rotationY,
                saved.rotationZ,
                saved.rotationW);

            GameObject placedObject = Instantiate(
                definition.prefab,
                position,
                rotation);

            placedObject.transform.localScale = new Vector3(
                saved.scaleX,
                saved.scaleY,
                saved.scaleZ);

            PlacedBuilding placedBuilding =
                placedObject.GetComponent<PlacedBuilding>();

            if (placedBuilding == null)
                placedBuilding = placedObject.AddComponent<PlacedBuilding>();

            Vector2Int origin = new Vector2Int(
                saved.originX,
                saved.originZ);

            bool isAreaObject =
                definition.placementType == PlacementType.Area;

            bool isPedestrianTarmac = isAreaObject &&
                definition.category == BuildCategory.PedestrianTarmac;
            bool isTarmac = isAreaObject && definition.category == BuildCategory.Tarmac;
            bool isFoundation = isAreaObject && !isTarmac && !isPedestrianTarmac;

            bool isEdgeObject =
                definition.placementType == PlacementType.Edge;

            EdgeDirection edgeDirection =
                (EdgeDirection)saved.edgeDirection;

            if (saved.isSurfacePlaced)
            {
                placedBuilding.InitializeSurface(
                    definition,
                    saved.rotation,
                    saved.instanceId);
            }
            else if (isEdgeObject)
            {
                placedBuilding.InitializeEdge(
                    definition,
                    origin,
                    Mathf.Max(1, saved.edgeLength),
                    edgeDirection);

                placedBuilding.SetInstanceId(saved.instanceId);
            }
            else
            {
                placedBuilding.Initialize(
                    definition,
                    origin,
                    Mathf.Max(1, saved.width),
                    Mathf.Max(1, saved.depth),
                    saved.rotation);

                placedBuilding.SetInstanceId(saved.instanceId);
            }

            if (!string.IsNullOrWhiteSpace(placedBuilding.InstanceId))
                restoredBuildingsById[placedBuilding.InstanceId] = placedBuilding;

            placedBuilding.RestoreAssignedAircraftGates(
                saved.assignedAircraftGateIds);

            placedBuilding.RestorePassengerBusAircraftGates(
                saved.passengerBusAircraftGateIds);

            if (!string.IsNullOrWhiteSpace(saved.wallInnerFinishId) ||
                !string.IsNullOrWhiteSpace(saved.wallOuterFinishId))
            {
                pendingWallFinishes.Add(
                    new KeyValuePair<PlacedBuilding, PlacedBuildingSaveData>(
                        placedBuilding,
                        saved));
            }

            if (saved.isSurfacePlaced &&
                !string.IsNullOrWhiteSpace(saved.supportingSurfaceInstanceId))
            {
                pendingSurfaceParents.Add(
                    new KeyValuePair<PlacedBuilding, string>(
                        placedBuilding,
                        saved.supportingSurfaceInstanceId));
            }

            if (placedBuilding.Definition.category == BuildCategory.Door)
            {
                DoorAccessController doorAccess =
                    placedObject.GetComponent<DoorAccessController>();

                // Older saves and legacy door prefabs may not have had an
                // access component. Add it so they receive Public two-way
                // defaults and the floor direction indicator.
                if (doorAccess == null)
                    doorAccess = placedObject.AddComponent<DoorAccessController>();

                if (saved.hasSavedDoorAccessSettings)
                {
                    List<AccessGroup> restoredAccessGroups =
                        new List<AccessGroup>(saved.allowedDoorAccessGroupIds.Count);

                    foreach (string groupId in saved.allowedDoorAccessGroupIds)
                        restoredAccessGroups.Add(accessGroupsById[groupId]);

                    doorAccess.RestoreSettings(
                        restoredAccessGroups,
                        saved.doorHasNoAccess,
                        saved.doorIsOneWay,
                        saved.doorDirectionInverted);
                }
            }

            CargoTugLotSpawner cargoTugLot =
                placedObject.GetComponent<CargoTugLotSpawner>();

            if (cargoTugLot != null)
            {
                cargoTugLot.RestorePurchasedTrailerSlots(
                    saved.purchasedCargoTrailerSlots);
            }

            // Rebuild the runway's logical ground-movement registration on load.
            if (placedObject.GetComponent<AircraftRunway>() != null)
            {
                RunwayNetworkRegistration registration =
                    placedObject.GetComponent<RunwayNetworkRegistration>();

                if (registration == null)
                {
                    registration =
                        placedObject.AddComponent<RunwayNetworkRegistration>();
                }

                registration.Initialize(
                    taxiwayNetwork,
                    gridSurface,
                    placedBuilding);
            }

            if (saved.hasFlightSchoolParkingDesignation)
            {
                HobbyAircraftParkingSpot parkingSpot =
                    placedObject.GetComponent<HobbyAircraftParkingSpot>();

                if (parkingSpot != null)
                {
                    parkingSpot.RestoreFlightSchoolDesignation(
                        saved.reservedForFlightSchool);
                }
            }

            // Recreate ownership data when the saved object had it.
            // Empty fields on older saves remain compatible.
            if (!string.IsNullOrWhiteSpace(saved.boundaryOwnershipId) ||
                (saved.boundaryOwnerIds != null &&
                 saved.boundaryOwnerIds.Count > 0))
            {
                FoundationBoundaryOwnership ownership =
                    placedObject.GetComponent<FoundationBoundaryOwnership>();

                if (ownership == null)
                {
                    ownership =
                        placedObject.AddComponent<FoundationBoundaryOwnership>();
                }

                ownership.Initialize(edgeOccupancy);
                ownership.RestoreOwnershipData(
                    saved.boundaryOwnershipId,
                    saved.boundaryOwnerIds);

                restoredOwnershipComponents.Add(ownership);
            }

            if (saved.isSurfacePlaced)
            {
                // Surface objects are parented to their supporting furniture
                // after every saved object has been instantiated.
            }
            else if (isFoundation || isTarmac || isPedestrianTarmac)
            {
                BuildSurface areaSurface = isPedestrianTarmac
                    ? BuildSurface.PedestrianTarmac
                    : isTarmac ? BuildSurface.Tarmac : BuildSurface.Foundation;

                if (isFoundation || isPedestrianTarmac)
                    DisableFoundationVisuals(placedObject);

                if (saved.hasCustomFoundationFootprint)
                {
                    // New saves store the actual remaining cells.
                    foreach (Vector2Int cell in saved.foundationCells)
                    {
                        BuildingWorldMutationService.RegisterAreaSurface(
                            gridSurface,
                            placedObject,
                            cell,
                            1,
                            1,
                            areaSurface);
                    }
                }
                else
                {
                    // Backward compatibility for older saves.
                    BuildingWorldMutationService.RegisterAreaSurface(
                        gridSurface,
                        placedObject,
                        origin,
                        Mathf.Max(1, saved.width),
                        Mathf.Max(1, saved.depth),
                        areaSurface);
                }

                if (isPedestrianTarmac)
                    restoredPedestrianTarmacAreas++;
                else if (isTarmac)
                    restoredTarmacAreas++;
                else
                    restoredFoundations++;
            }
            else if (isEdgeObject)
            {
                // Wall-mounted fixtures reference an edge but do not own it.
                if (!definition.isWallMounted)
                {
                    int edgeLength = Mathf.Max(1, saved.edgeLength);

                    for (int i = 0; i < edgeLength; i++)
                    {
                        Vector2Int edgeCell = origin;

                        if (edgeDirection == EdgeDirection.Horizontal)
                            edgeCell.x += i;
                        else
                            edgeCell.y += i;

                        BuildingWorldMutationService.RegisterEdgeOccupancy(
                            placedObject,
                            edgeOccupancy,
                            new GridEdge(edgeCell, edgeDirection));
                    }

                    restoredEdges++;
                }
            }
            else if (!saved.isSurfacePlaced)
            {
                BuildingWorldMutationService.RegisterCellOccupancy(
                    placedObject,
                    gridOccupancy,
                    origin,
                    Mathf.Max(1, saved.width),
                    Mathf.Max(1, saved.depth));
            }

            restoredBuildings++;
        }

        // Restore wall finishes after all foundation cells exist, so the
        // renderer can identify the inner face from adjacent foundation cells.
        if (wallFinishRenderer == null)
            wallFinishRenderer = FindAnyObjectByType<WallFinishRenderer>();

        if (wallFinishRenderer != null)
        {
            foreach (KeyValuePair<PlacedBuilding, PlacedBuildingSaveData> entry
                     in pendingWallFinishes)
            {
                if (entry.Key == null || entry.Value == null)
                    continue;

                wallFinishRenderer.RestoreFinish(
                    entry.Key,
                    entry.Value.wallInnerFinishId,
                    entry.Value.wallOuterFinishId);
            }
        }
        else if (pendingWallFinishes.Count > 0)
        {
            LogWarning(
                "AirportWorldResetController: Save contains wall finishes, " +
                "but WallFinishRenderer is missing. Those finishes were not restored.");
        }

        // Resolve surface parents only after all placed objects exist.
        foreach (KeyValuePair<PlacedBuilding, string> relationship
                 in pendingSurfaceParents)
        {
            if (relationship.Key == null)
                continue;

            if (restoredBuildingsById.TryGetValue(
                    relationship.Value,
                    out PlacedBuilding support) &&
                support != null)
            {
                relationship.Key.SetSupportingSurface(support);
            }
            else
            {
                LogWarning(
                    $"Could not restore supporting surface " +
                    $"'{relationship.Value}' for " +
                    $"'{relationship.Key.name}'.");
            }
        }

        // Resolve relationships after every saved object is instantiated.
        FoundationBoundaryOwnership.ResolveSavedOwnership(
            restoredOwnershipComponents);

        // Restore pipeline cells only after all building connectors exist.
        ResolvePipelineReferences();

        if (pipelinePrefabRuleManager != null)
            pipelinePrefabRuleManager.RestorePipes(data.pipelineCells);
        else if (data.pipelineCells.Count > 0)
        {
            LogError(
                "AirportWorldResetController: The save contains pipeline " +
                "cells, but PipelinePrefabRuleManager is missing.");
            return false;
        }

        if (pipelineNetworkManager != null)
            pipelineNetworkManager.RestoreSavedFuelInventories(data.pipelineNetworks);
        else if (data.pipelineNetworks.Count > 0)
        {
            LogError(
                "AirportWorldResetController: The save contains shared fuel " +
                "inventories, but PipelineNetworkManager is missing.");
            return false;
        }

        // 2. Restore roads and their logical connections.
        foreach (RoadCellSaveData savedRoad in data.roadCells)
        {
            Vector2Int cell = new Vector2Int(
                savedRoad.x,
                savedRoad.z);

            RoadDirection direction;

            if (savedRoad.directionX == 0 &&
                savedRoad.directionZ == 1)
            {
                direction = RoadDirection.North;
            }
            else if (savedRoad.directionX == 1 &&
                     savedRoad.directionZ == 0)
            {
                direction = RoadDirection.East;
            }
            else if (savedRoad.directionX == 0 &&
                     savedRoad.directionZ == -1)
            {
                direction = RoadDirection.South;
            }
            else if (savedRoad.directionX == -1 &&
                     savedRoad.directionZ == 0)
            {
                direction = RoadDirection.West;
            }
            else
            {
                LogError(
                    $"Invalid saved road direction at cell {cell}: " +
                    $"({savedRoad.directionX}, {savedRoad.directionZ}).");

                return false;
            }

            roadNetwork.AddRoad(cell, direction);

            gridSurface.RegisterRoadArea(
                cell,
                RoadNetwork.RoadModuleSize,
                RoadNetwork.RoadModuleSize);

            restoredRoadCells++;
        }

        // Rebuild road visuals after all logical road connections exist.
        roadModuleRuleManager.RefreshAllRoadModules();

        // 3. Restore taxiway network cells and centerline membership.
        // Do not restore taxiway Tilemap tiles. The prefab manager owns
        // taxiway visuals and rebuilds them from saved placement areas.
        foreach (TaxiwayCellSaveData savedTaxiway in data.taxiwayCells)
        {
            Vector2Int cell = new Vector2Int(
                savedTaxiway.x,
                savedTaxiway.z);

            BuildableDefinition definition =
                FindDefinition(savedTaxiway.definitionId);

            if (definition == null)
            {
                LogError(
                    $"Cannot restore taxiway definition " +
                    $"'{savedTaxiway.definitionId}'.");

                return false;
            }

            taxiwayNetwork.AddTaxiwayCell(cell, definition);

            if (taxiwayNetwork.IsTaxiway(cell))
                gridSurface.RegisterTaxiwayCell(cell);

            if (savedTaxiway.isCenterline)
            {
                taxiwayNetwork.AddTaxiwayCenterlineCell(cell);
                restoredCenterlineCells++;
            }

            restoredTaxiwayCells++;
        }

        // Restore the original placement rectangles and let the manager
        // generate straight, curved, T-junction and intersection prefabs.
        taxiwayPrefabRuleManager.RestorePlacementAreas(
            data.taxiwayAreas);

        // Taxiway restoration can touch cells that also have runway
        // registrations. Reassert the final runway surface afterward.
        RunwayNetworkRegistration[] runwayRegistrations =
            FindObjectsByType<RunwayNetworkRegistration>(
                FindObjectsInactive.Include);

        foreach (RunwayNetworkRegistration registration
                 in runwayRegistrations)
        {
            if (registration != null)
                registration.RefreshSurfaceRegistration();
        }

        foundationTilemapController.RefreshFromGridSurface();

        if (tarmacTilemapController != null)
            tarmacTilemapController.RefreshFromGridSurface();

        if (pedestrianTarmacTilemapController == null)
            pedestrianTarmacTilemapController = FindAnyObjectByType<TarmacPedestrianTilemapController>();
        if (pedestrianTarmacTilemapController != null)
            pedestrianTarmacTilemapController.RefreshFromGridSurface();

        if (floorFinishRenderer == null)
            floorFinishRenderer = FindAnyObjectByType<FloorFinishRenderer>();

        if (floorFinishRenderer != null)
            floorFinishRenderer.RestoreSaveData(data.floorFinishCells);
        else if (data.floorFinishCells.Count > 0)
        {
            LogWarning(
                "AirportWorldResetController: Save contains floor finishes, " +
                "but FloorFinishRenderer is missing. Those finishes were not restored.");
        }

        // 4. Refresh room detection and restore room-purpose assignments
        // after the saved foundations and boundaries are back in place.
        ResolveRoomPurposeReferences();

        if (roomDetectionController != null)
            roomDetectionController.RefreshRooms();

        if (roomPurposeController != null)
        {
            roomPurposeController.RestoreAssignments(
                data.roomPurposeAssignments);
        }
        else
        {
            LogWarning(
                "AirportWorldResetController: RoomPurposeController was " +
                "not found. The airport loaded, but room-purpose assignments " +
                "could not be restored.");
        }

        RestoreSavedZones(data);

        AirportManagementController airportManagementController =
            AirportManagementController.Instance != null
                ? AirportManagementController.Instance
                : FindAnyObjectByType<AirportManagementController>();

        if (airportManagementController != null)
        {
            airportManagementController.RefreshOfficeStatus();
            airportManagementController.RestoreCustomFeeSettingsFromSave(
                data.hasCustomAirportFees ? data.airportFeeSettings : null);
        }

        if (data.hasSavedAirportSecurity)
        {
            AirportSecurityManager securityManager =
                FindAnyObjectByType<AirportSecurityManager>();

            if (securityManager != null)
            {
                securityManager.airportSecurity =
                    Mathf.Clamp(data.airportSecurityLevel, 0, 1);
            }
            else
            {
                LogWarning(
                    "Save contains an airport security level, but " +
                    "AirportSecurityManager was not found.");
            }
        }

        // 5. Restore saved game time, speed, and balance.
        gameTimeManager.SetGameDate(data.gameDay, data.gameTimeSeconds);
        gameTimeManager.SetSpeed(
            Mathf.RoundToInt(data.gameSpeedMultiplier));

        economyManager.RestoreBalanceFromSave(data.balance);
        economyManager.RestoreTransactionsFromSave(data.financialTransactions);

        if (data.hasAirlineManagementData)
        {
            AirlineContractOfferManager savedContractManager =
                FindAnyObjectByType<AirlineContractOfferManager>();
            AirlineContractPerformanceTracker savedPerformanceTracker =
                FindAnyObjectByType<AirlineContractPerformanceTracker>();

            if (savedPerformanceTracker != null)
                savedPerformanceTracker.RestoreRelationshipsFromSave(
                    data.airlineManagement.relationships);

            if (savedContractManager != null)
                savedContractManager.RestoreFromSave(data.airlineManagement);
            else
                LogWarning(
                    "Save contains airline contract state, but " +
                    "AirlineContractOfferManager was not found.");
        }

        // The manager's startup evaluation may have run before this save was
        // restored, when the scene still contained the empty new-game airport.
        // Restore saved contract state first, then refresh interest and retry
        // offer generation against the loaded layout.
        AirlineContractOfferManager contractOfferManager =
            FindAnyObjectByType<AirlineContractOfferManager>();

        if (contractOfferManager != null)
        {
            contractOfferManager.RefreshAfterAirportLoaded();
        }
        else
        {
            AirlineAirportSnapshotCollector snapshotCollector =
                FindAnyObjectByType<AirlineAirportSnapshotCollector>();

            if (snapshotCollector != null)
                snapshotCollector.RefreshAllAirlines();
        }


        // Refresh the gate registry against the restored airport and then
        // replace the active schedule with this slot's saved schedule.
        bool scheduleRestored =
            flightManagementUIController.LoadScheduleForAirportSave(
                data.flightSchedule);

        if (!scheduleRestored)
        {
            LogError(
                $"AirportWorldResetController: Airport slot {slot} was " +
                "restored, but its flight schedule could not be loaded. " +
                "The active schedule may be empty.");
        }

        Log(
            $"AirportWorldResetController: Restore from slot {slot} finished. " +
            $"Objects: {restoredBuildings}, " +
            $"foundations: {restoredFoundations}, " +
            $"tarmac areas: {restoredTarmacAreas}, " +
            $"pedestrian tarmac areas: {restoredPedestrianTarmacAreas}, " +
            $"edge owners: {restoredEdges}, " +
            $"road cells: {restoredRoadCells}, " +
            $"taxiway cells: {restoredTaxiwayCells}, " +
            $"centerline cells: {restoredCenterlineCells}, " +
            $"pipeline cells: {data.pipelineCells.Count}, " +
            $"saved fuel networks: {data.pipelineNetworks.Count}, " +
            $"taxiway placement areas: {data.taxiwayAreas.Count}, " +
            $"room assignments saved: {data.roomPurposeAssignments.Count}, " +
            $"scheduled flights saved: {data.flightSchedule.Count}. " +
            $"Balance: ${economyManager.Balance:N0}. " +
            $"Game time: {gameTimeManager.FormattedTime}, " +
            $"speed: {gameTimeManager.CurrentSpeedMultiplier}x.");

        return scheduleRestored;
    }

    private bool ValidateSavedZones(AirportSaveData data)
    {
        if (data.zones == null || data.zones.Count == 0)
            return true;

        ZoneManager zoneManager = FindAnyObjectByType<ZoneManager>();
        if (zoneManager == null)
        {
            LogError(
                "AirportWorldResetController: Save contains zones, but " +
                "ZoneManager is missing. The current airport has not been changed.");
            return false;
        }

        HashSet<string> zoneIds = new HashSet<string>();
        foreach (ZoneSaveData zone in data.zones)
        {
            if (zone == null ||
                string.IsNullOrWhiteSpace(zone.id) ||
                zone.type == ZoneType.None ||
                zone.cells == null ||
                zone.cells.Count == 0 ||
                !zoneIds.Add(zone.id))
            {
                LogError(
                    "AirportWorldResetController: Save contains an invalid " +
                    "or duplicate zone record. The current airport has not been changed.");
                return false;
            }

            HashSet<Vector2Int> uniqueCells = new HashSet<Vector2Int>();
            foreach (Vector2Int cell in zone.cells)
            {
                if (!zoneManager.IsFootprintValid(cell, 1, 1) ||
                    !uniqueCells.Add(cell))
                {
                    LogError(
                        $"AirportWorldResetController: Zone '{zone.id}' " +
                        $"contains an invalid or duplicate grid cell {cell}. " +
                        "The current airport has not been changed.");
                    return false;
                }
            }
        }

        return true;
    }

    private void RestoreSavedZones(AirportSaveData data)
    {
        ZoneManager zoneManager = FindAnyObjectByType<ZoneManager>();
        if (zoneManager == null)
        {
            if (data.zones != null && data.zones.Count > 0)
            {
                LogWarning(
                    "AirportWorldResetController: Saved zones could not be " +
                    "restored because ZoneManager is missing.");
            }
            return;
        }

        zoneManager.ClearAllZones();

        if (data.zones == null)
            return;

        int restoredCount = 0;
        foreach (ZoneSaveData savedZone in data.zones)
        {
            if (savedZone == null)
                continue;

            if (zoneManager.TryRestoreZone(
                savedZone.id,
                savedZone.type,
                savedZone.cells))
            {
                restoredCount++;
            }
            else
            {
                LogError(
                    $"AirportWorldResetController: Could not restore zone " +
                    $"'{savedZone.id}'.");
            }
        }

        zoneManager.NotifyZonesRestored();
        Log(
            $"AirportWorldResetController: Restored {restoredCount} zones.");
    }

    private Dictionary<string, AccessGroup> BuildAccessGroupLookup()
    {
        Dictionary<string, AccessGroup> groupsById =
            new Dictionary<string, AccessGroup>();

        // Access groups are stored in Resources/AccessGroups so they are
        // reliably available in editor and player builds during restore.
        AccessGroup[] loadedGroups =
            Resources.LoadAll<AccessGroup>("AccessGroups");

        foreach (AccessGroup group in loadedGroups)
        {
            if (group == null || string.IsNullOrWhiteSpace(group.name))
                continue;

            if (!groupsById.ContainsKey(group.name))
                groupsById.Add(group.name, group);
        }

        return groupsById;
    }

    private bool ValidateSavedDoorAccessGroups(
        AirportSaveData data,
        Dictionary<string, AccessGroup> groupsById)
    {
        foreach (PlacedBuildingSaveData saved in data.placedBuildings)
        {
            if (saved == null || !saved.hasSavedDoorAccessSettings)
                continue;

            foreach (string groupId in saved.allowedDoorAccessGroupIds)
            {
                if (groupsById.ContainsKey(groupId))
                    continue;

                LogError(
                    $"AirportWorldResetController: Door access group " +
                    $"'{groupId}' referenced by '{saved.definitionId}' " +
                    "could not be found. The current airport has not been changed.");

                return false;
            }
        }

        return true;
    }

    private bool ValidateBuildCatalog()
    {
        if (buildCatalog == null || buildCatalog.buildables == null)
        {
            LogError(
                "AirportWorldResetController: BuildCatalog is missing " +
                "or has no buildables assigned.");

            return false;
        }

        return true;
    }

    private bool ValidateSavedDefinitions(
        AirportSaveData data,
        bool requireWorldTransforms)
    {
        Dictionary<string, PlacedBuildingSaveData> savedByInstanceId =
            new Dictionary<string, PlacedBuildingSaveData>();

        foreach (PlacedBuildingSaveData saved in data.placedBuildings)
        {
            BuildableDefinition definition =
                FindDefinition(saved.definitionId);

            if (definition == null)
            {
                LogError(
                    $"Save references missing building definition ID " +
                    $"'{saved.definitionId}'. The airport has not been changed.");

                return false;
            }

            if (definition.prefab == null)
            {
                LogError(
                    $"BuildableDefinition '{saved.definitionId}' has no prefab.");

                return false;
            }

            if (requireWorldTransforms && !saved.hasWorldTransform)
            {
                LogError(
                    $"Saved object '{saved.definitionId}' has no saved " +
                    "world transform. The airport has not been changed.");

                return false;
            }

            if (!string.IsNullOrWhiteSpace(saved.instanceId))
            {
                if (savedByInstanceId.ContainsKey(saved.instanceId))
                {
                    LogError(
                        $"Save contains duplicate placed-object instance ID " +
                        $"'{saved.instanceId}'.");

                    return false;
                }

                savedByInstanceId.Add(saved.instanceId, saved);
            }

            if (saved.isSurfacePlaced &&
                (string.IsNullOrWhiteSpace(saved.instanceId) ||
                 string.IsNullOrWhiteSpace(saved.supportingSurfaceInstanceId) ||
                 saved.instanceId == saved.supportingSurfaceInstanceId))
            {
                LogError(
                    $"Surface-placed object '{saved.definitionId}' has an " +
                    "invalid supporting-surface relationship.");

                return false;
            }
        }

        foreach (PlacedBuildingSaveData saved in data.placedBuildings)
        {
            if (!saved.isSurfacePlaced)
                continue;

            if (!savedByInstanceId.TryGetValue(
                    saved.supportingSurfaceInstanceId,
                    out PlacedBuildingSaveData supportSave))
            {
                LogError(
                    $"Surface-placed object '{saved.definitionId}' references " +
                    $"missing support ID '{saved.supportingSurfaceInstanceId}'.");

                return false;
            }

            BuildableDefinition supportDefinition =
                FindDefinition(supportSave.definitionId);

            if (supportDefinition == null ||
                !supportDefinition.canSupportSurfaceObjects)
            {
                LogError(
                    $"Object '{supportSave.definitionId}' is saved as a " +
                    "supporting surface but its BuildableDefinition does not " +
                    "allow surface objects.");

                return false;
            }
        }

        foreach (TaxiwayCellSaveData savedTaxiway in data.taxiwayCells)
        {
            if (FindDefinition(savedTaxiway.definitionId) == null)
            {
                LogError(
                    $"Save references missing taxiway definition ID " +
                    $"'{savedTaxiway.definitionId}'. The airport has not " +
                    "been changed.");

                return false;
            }
        }

        return true;
    }

    private BuildableDefinition FindDefinition(string definitionId)
    {
        if (string.IsNullOrWhiteSpace(definitionId) ||
            buildCatalog == null ||
            buildCatalog.buildables == null)
        {
            return null;
        }

        foreach (BuildableDefinition definition in buildCatalog.buildables)
        {
            if (definition != null && definition.id == definitionId)
                return definition;
        }

        return null;
    }

    private bool HasDefinition(string definitionId)
    {
        return FindDefinition(definitionId) != null;
    }

    private void DisableFoundationVisuals(GameObject foundationObject)
    {
        Renderer[] renderers =
            foundationObject.GetComponentsInChildren<Renderer>(true);

        foreach (Renderer renderer in renderers)
            renderer.enabled = false;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}