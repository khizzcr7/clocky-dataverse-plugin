// page through a FetchXML result with the paging cookie

async function fetchAllPages(entitySetName, buildFetchXml, versionIds) {
  const allRows = [];
  let page = 1;
  let pagingCookie = "";
  while (true) {
    const fetchXml = buildFetchXml(page, pagingCookie, versionIds);
    const response = await Xrm.WebApi.retrieveMultipleRecords(
      entitySetName,
      `?fetchXml=${encodeURIComponent(fetchXml)}`
    );
    allRows.push(...response.entities);
    if (!response["@odata.nextLink"]) break;
    const nextUrl = new URL(response["@odata.nextLink"], window.location.origin);
    const nextFetchXml = decodeURIComponent(nextUrl.searchParams.get("fetchXml") || "");
    pagingCookie = (nextFetchXml.match(/paging-cookie="([^"]*)"/) || [])[1] || "";
    page += 1;
  }
  return allRows;
}
