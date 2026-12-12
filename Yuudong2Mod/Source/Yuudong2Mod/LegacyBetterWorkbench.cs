using RimWorld.Planet;

// Better Workbench Management를 뺀 뒤에도 그 월드 컴포넌트가 든 세이브를 오류 없이 불러오게 이름만 남긴다.
// 안의 데이터는 읽지 않는다. 지시서별 설정은 작업 지시서 도구(BillTools.cs)가 지시서 안에서 이어받는다.
namespace ImprovedWorkbenches
{
    public class ExtendedBillDataStorage : WorldComponent
    {
        public ExtendedBillDataStorage(World world) : base(world)
        {
        }
    }

    public class WorktableRestrictionDataStorage : WorldComponent
    {
        public WorktableRestrictionDataStorage(World world) : base(world)
        {
        }
    }
}
