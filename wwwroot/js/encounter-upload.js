const form = document.getElementById("encounter-upload");
const hmo = form.elements.namedItem("hmoId");
const facility = form.elements.namedItem("providerId");
const status = document.getElementById("encounter-facility-status");
const options = [...document.getElementById("encounter-facility-options").content.querySelectorAll("option")];
const clinical = form.querySelector('[name="clinicalImport"]');
const levels = [...form.querySelectorAll('[name="encounterLevel"]')];
const templateLink = document.getElementById("encounter-template-link");

function updateFacilities(preferredFacility) {
    const level = levels.find(input => input.checked)?.value || "Primary";
    const matches = options.filter(option => (hmo.value === "0" || option.dataset.hmo === hmo.value)
        && option.dataset.level?.toLowerCase() === level.toLowerCase());
    const templateUrl = new URL(templateLink.href, window.location.href);
    templateUrl.searchParams.set("encounterLevel", level);
    templateLink.href = templateUrl.toString();
    facility.replaceChildren(new Option("Match facility from Excel", "0"), ...matches.map(option => option.cloneNode(true)));
    facility.value = matches.some(option => option.value === preferredFacility) ? preferredFacility : "0";
    facility.disabled = false;
    clinical.disabled = !Number(facility.value);
    status.textContent = hmo.value === "0" ? "Excel names are matched against registered facilities."
        : matches.length === 0 ? `This HMO has no active ${level.toLowerCase()} facilities.` : "";
}

hmo.addEventListener("change", () => updateFacilities(""));
levels.forEach(input => input.addEventListener("change", () => updateFacilities("")));
facility.addEventListener("change", () => { clinical.disabled = !Number(facility.value); });
window.addEventListener("pageshow", () => updateFacilities(facility.value));
updateFacilities(facility.value);
