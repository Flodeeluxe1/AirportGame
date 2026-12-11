using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Owns selection highlights, wall tint restoration, and drag selection visuals.
/// Selection state remains owned by BuildingSelectionController.
/// </summary>
public sealed class BuildingSelectionVisualController
{
    private readonly GridManager gridManager;
    private readonly GridSurface gridSurface;
    private readonly Color highlightColor;
    private readonly Color wallHighlightColor;
    private readonly float wallHighlightStrength;
    private readonly Color selectionBoxColor;
    private readonly Color selectionBorderColor;
    private readonly Action<string> logError;

    private readonly List<GameObject> highlights = new List<GameObject>();
    private readonly Dictionary<Renderer, MaterialPropertyBlock> originalWallPropertyBlocks =
        new Dictionary<Renderer, MaterialPropertyBlock>();

    private Material highlightMaterial;
    private Material selectionBoxMaterial;
    private GameObject selectionBox;
    private LineRenderer selectionBorder;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    private const float SELECTION_HEIGHT_OFFSET = 0.05f;
    private const float SELECTION_BORDER_WIDTH = 0.025f;

    public BuildingSelectionVisualController(
        GridManager gridManager,
        GridSurface gridSurface,
        Color highlightColor,
        Color wallHighlightColor,
        float wallHighlightStrength,
        Color selectionBoxColor,
        Color selectionBorderColor,
        Action<string> logError)
    {
        this.gridManager = gridManager;
        this.gridSurface = gridSurface;
        this.highlightColor = highlightColor;
        this.wallHighlightColor = wallHighlightColor;
        this.wallHighlightStrength = wallHighlightStrength;
        this.selectionBoxColor = selectionBoxColor;
        this.selectionBorderColor = selectionBorderColor;
        this.logError = logError;
    }

    public void Initialize()
    {
        CreateHighlightMaterial();
        CreateSelectionBoxMaterial();
        CreateSelectionVisuals();
    }

    public void RefreshHighlights(
        List<GameObject> selectedObjects,
        HashSet<Vector2Int> selectedRoadCells,
        HashSet<Vector2Int> selectedTaxiwayCells,
        HashSet<Vector2Int> selectedPipelineCells,
        bool isDragging,
        bool deleteSelectionMode,
        Vector2Int selectionOrigin,
        int selectionWidth,
        int selectionDepth)
    {
        ClearHighlights();

        bool hasDragSelection = isDragging || deleteSelectionMode;

        foreach (GameObject building in selectedObjects)
        {
            if (building == null)
                continue;

            PlacedBuilding placedBuilding = building.GetComponent<PlacedBuilding>();
            if (placedBuilding == null || placedBuilding.IsSurfacePlaced)
                continue;

            bool isFoundation =
                placedBuilding.Definition != null &&
                placedBuilding.Definition.placementType == PlacementType.Area;

            if (isFoundation && deleteSelectionMode && hasDragSelection)
            {
                for (int x = 0; x < selectionWidth; x++)
                {
                    for (int z = 0; z < selectionDepth; z++)
                    {
                        Vector2Int cell = selectionOrigin + new Vector2Int(x, z);

                        if (cell.x < placedBuilding.Origin.x ||
                            cell.y < placedBuilding.Origin.y ||
                            cell.x >= placedBuilding.Origin.x + placedBuilding.Width ||
                            cell.y >= placedBuilding.Origin.y + placedBuilding.Depth)
                            continue;

                        if (gridSurface != null &&
                            !gridSurface.IsSurfaceOwner(cell, building))
                            continue;

                        CreateCellHighlight(cell);
                    }
                }

                continue;
            }

            if (placedBuilding.IsEdgeBuilding)
                HighlightWallObject(building);
            else
                CreateHighlights(placedBuilding);
        }

        foreach (Vector2Int cell in selectedRoadCells)
            CreateCellHighlight(cell);

        foreach (Vector2Int cell in selectedTaxiwayCells)
            CreateCellHighlight(cell);

        foreach (Vector2Int cell in selectedPipelineCells)
            CreateCellHighlight(cell);
    }

    public void UpdateSelectionVisuals(
        Vector2Int origin,
        int width,
        int depth)
    {
        if (selectionBox == null || selectionBorder == null || gridManager == null)
            return;

        Vector3 bottomLeft = gridManager.GridToWorld(origin);
        Vector3 topRight = gridManager.GridToWorld(origin + new Vector2Int(width, depth));

        Vector3 bottomRight = new Vector3(topRight.x, bottomLeft.y, bottomLeft.z);
        Vector3 topLeft = new Vector3(bottomLeft.x, bottomLeft.y, topRight.z);

        float y = gridManager.transform.position.y + SELECTION_HEIGHT_OFFSET;
        bottomLeft.y = y;
        bottomRight.y = y;
        topRight.y = y;
        topLeft.y = y;

        Vector3 center = (bottomLeft + topRight) * 0.5f;
        selectionBox.transform.position = center;
        selectionBox.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        selectionBox.transform.localScale = new Vector3(
            width * gridManager.CellSize,
            depth * gridManager.CellSize,
            1f);

        selectionBorder.SetPosition(0, bottomLeft);
        selectionBorder.SetPosition(1, bottomRight);
        selectionBorder.SetPosition(2, topRight);
        selectionBorder.SetPosition(3, topLeft);

        selectionBox.SetActive(true);
        selectionBorder.enabled = true;
    }

    public void HideSelectionVisuals()
    {
        if (selectionBox != null)
            selectionBox.SetActive(false);

        if (selectionBorder != null)
            selectionBorder.enabled = false;
    }

    public void ClearHighlights()
    {
        RestoreWallHighlights();

        foreach (GameObject highlight in highlights)
        {
            if (highlight != null)
                UnityEngine.Object.Destroy(highlight);
        }

        highlights.Clear();
    }

    public void Dispose()
    {
        ClearHighlights();

        if (selectionBox != null)
            UnityEngine.Object.Destroy(selectionBox);

        if (highlightMaterial != null)
            UnityEngine.Object.Destroy(highlightMaterial);

        if (selectionBoxMaterial != null)
            UnityEngine.Object.Destroy(selectionBoxMaterial);
    }

    private void HighlightWallObject(GameObject wall)
    {
        Renderer[] renderers = wall.GetComponentsInChildren<Renderer>(true);

        foreach (Renderer wallRenderer in renderers)
        {
            if (wallRenderer == null || originalWallPropertyBlocks.ContainsKey(wallRenderer))
                continue;

            Material[] materials = wallRenderer.sharedMaterials;
            bool supportsBaseColor = false;
            bool supportsColor = false;
            Color originalColor = Color.white;

            foreach (Material material in materials)
            {
                if (material == null)
                    continue;

                if (!supportsBaseColor && material.HasProperty(BaseColorId))
                {
                    supportsBaseColor = true;
                    originalColor = material.GetColor(BaseColorId);
                }
                else if (!supportsColor && material.HasProperty(ColorId))
                {
                    supportsColor = true;
                    if (!supportsBaseColor)
                        originalColor = material.GetColor(ColorId);
                }
            }

            if (!supportsBaseColor && !supportsColor)
                continue;

            MaterialPropertyBlock originalBlock = new MaterialPropertyBlock();
            wallRenderer.GetPropertyBlock(originalBlock);
            originalWallPropertyBlocks.Add(wallRenderer, originalBlock);

            MaterialPropertyBlock highlightBlock = new MaterialPropertyBlock();
            wallRenderer.GetPropertyBlock(highlightBlock);

            if (supportsBaseColor && originalBlock.HasColor(BaseColorId))
                originalColor = originalBlock.GetColor(BaseColorId);
            else if (!supportsBaseColor && supportsColor && originalBlock.HasColor(ColorId))
                originalColor = originalBlock.GetColor(ColorId);

            Color targetColor = wallHighlightColor;
            targetColor.a = originalColor.a;
            Color tintedColor = Color.Lerp(originalColor, targetColor, wallHighlightStrength);

            if (supportsBaseColor)
                highlightBlock.SetColor(BaseColorId, tintedColor);

            if (supportsColor)
                highlightBlock.SetColor(ColorId, tintedColor);

            wallRenderer.SetPropertyBlock(highlightBlock);
        }
    }

    private void RestoreWallHighlights()
    {
        foreach (KeyValuePair<Renderer, MaterialPropertyBlock> entry in originalWallPropertyBlocks)
        {
            if (entry.Key != null)
                entry.Key.SetPropertyBlock(entry.Value);
        }

        originalWallPropertyBlocks.Clear();
    }

    private void CreateHighlights(PlacedBuilding building)
    {
        int highlightWidth = building.Width;
        int highlightDepth = building.Depth;

        if (building.IsEdgeBuilding)
        {
            if (building.EdgeDirection == EdgeDirection.Horizontal)
            {
                highlightWidth = Mathf.Max(1, building.EdgeLength);
                highlightDepth = 1;
            }
            else
            {
                highlightWidth = 1;
                highlightDepth = Mathf.Max(1, building.EdgeLength);
            }
        }

        for (int x = 0; x < highlightWidth; x++)
        {
            for (int z = 0; z < highlightDepth; z++)
                CreateCellHighlight(building.Origin + new Vector2Int(x, z));
        }
    }

    private void CreateCellHighlight(Vector2Int cell)
    {
        if (gridManager == null || highlightMaterial == null)
            return;

        GameObject highlight = GameObject.CreatePrimitive(PrimitiveType.Quad);
        highlight.name = "Selection Highlight";

        Collider collider = highlight.GetComponent<Collider>();
        if (collider != null)
            UnityEngine.Object.Destroy(collider);

        highlight.transform.position =
            gridManager.GridToWorldCenter(cell) + Vector3.up * 0.03f;
        highlight.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        highlight.transform.localScale = new Vector3(
            gridManager.CellSize * 0.94f,
            gridManager.CellSize * 0.94f,
            1f);

        Renderer renderer = highlight.GetComponent<Renderer>();
        renderer.material = highlightMaterial;
        highlights.Add(highlight);
    }

    private void CreateSelectionVisuals()
    {
        selectionBox = GameObject.CreatePrimitive(PrimitiveType.Quad);
        selectionBox.name = "Grid Selection Box";

        Collider collider = selectionBox.GetComponent<Collider>();
        if (collider != null)
            UnityEngine.Object.Destroy(collider);

        Renderer renderer = selectionBox.GetComponent<Renderer>();
        renderer.material = selectionBoxMaterial;

        selectionBorder = selectionBox.AddComponent<LineRenderer>();
        selectionBorder.useWorldSpace = true;
        selectionBorder.loop = true;
        selectionBorder.startWidth = SELECTION_BORDER_WIDTH;
        selectionBorder.endWidth = SELECTION_BORDER_WIDTH;
        selectionBorder.material = CreateSelectionBorderMaterial();
        selectionBorder.positionCount = 4;

        HideSelectionVisuals();
    }

    private void CreateSelectionBoxMaterial()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
        {
            logError?.Invoke("Could not find URP Unlit shader.");
            return;
        }

        selectionBoxMaterial = new Material(shader);
        selectionBoxMaterial.name = "Grid Selection Box Material";
        selectionBoxMaterial.SetFloat("_Surface", 1.0f);
        selectionBoxMaterial.SetFloat("_Blend", 0.0f);
        selectionBoxMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        selectionBoxMaterial.DisableKeyword("_ALPHATEST_ON");
        selectionBoxMaterial.DisableKeyword("_ALPHAMODULATE_ON");

        if (selectionBoxMaterial.HasProperty("_BaseColor"))
        {
            Color color = selectionBoxColor;
            color.a = 0.15f;
            selectionBoxMaterial.SetColor("_BaseColor", color);
        }

        selectionBoxMaterial.SetFloat("_ReceiveShadows", 0.0f);
        selectionBoxMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        selectionBoxMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        selectionBoxMaterial.SetInt("_ZWrite", 0);
        selectionBoxMaterial.renderQueue = 3000;
    }

    private Material CreateSelectionBorderMaterial()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
        {
            logError?.Invoke("Could not find URP Unlit shader.");
            return null;
        }

        Material material = new Material(shader);
        material.name = "Grid Selection Border Material";
        if (material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", selectionBorderColor);
        material.renderQueue = 3000;
        return material;
    }

    private void CreateHighlightMaterial()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
        {
            logError?.Invoke("Could not find URP Unlit shader.");
            return;
        }

        highlightMaterial = new Material(shader);
        highlightMaterial.name = "Building Selection Material";
        if (highlightMaterial.HasProperty("_BaseColor"))
            highlightMaterial.SetColor("_BaseColor", highlightColor);
        highlightMaterial.renderQueue = 3000;
    }
}
