import type { ReportSortOrder } from "../api/reports.ts";

// 「すべて」の値。サーバーは facility が空なら絞り込まない
const allFacilitiesValue = "";

export function ReportFilters({
	facilities,
	facility,
	sort,
	onFacilityChanged,
	onSortChanged,
}: {
	facilities: string[];
	facility: string | null;
	sort: ReportSortOrder;
	onFacilityChanged: (facility: string | null) => void;
	onSortChanged: (sort: ReportSortOrder) => void;
}) {
	return (
		<div className="report-filters">
			<label className="report-filters__field">
				施設
				<select
					className="report-filters__select"
					value={facility ?? allFacilitiesValue}
					onChange={(event) => {
						const selectedValue = event.target.value;
						onFacilityChanged(
							selectedValue === allFacilitiesValue ? null : selectedValue,
						);
					}}
				>
					<option value={allFacilitiesValue}>すべて</option>
					{facilities.map((facilityName) => (
						<option key={facilityName} value={facilityName}>
							{facilityName}
						</option>
					))}
				</select>
			</label>
			<label className="report-filters__field">
				並び順
				<select
					className="report-filters__select"
					value={sort}
					onChange={(event) =>
						onSortChanged(event.target.value as ReportSortOrder)
					}
				>
					<option value="newest">作業日が新しい順</option>
					<option value="oldest">作業日が古い順</option>
				</select>
			</label>
		</div>
	);
}
