using FmcgErp.Core.Orders;
using Xunit;

namespace FmcgErp.Tests;

public class MultiOrderSplitterTests
{
    [Fact]
    public void EmptyOrWhitespaceTextReturnsEmpty()
    {
        Assert.Empty(MultiOrderSplitter.Split(null));
        Assert.Empty(MultiOrderSplitter.Split(""));
        Assert.Empty(MultiOrderSplitter.Split("   \n\t  "));
    }

    [Fact]
    public void SingleShopOrderReturnsSingleExtractedOrder()
    {
        var text = "Shree Gajanan store\nLays 2\nLeavit 3";
        var result = MultiOrderSplitter.Split(text);

        Assert.Single(result);
        Assert.Equal("Shree Gajanan store", result[0].CustomerName);
        Assert.Equal(text, result[0].Text);
    }

    [Fact]
    public void NumberedItemsInSingleOrderAreNotTreatedAsMultipleShops()
    {
        // 1 order with 3 numbered items:
        var text = "Shree Gajanan store\n1. Lays 2\n2. Leavit 3\n3. Kurkure 5";
        var result = MultiOrderSplitter.Split(text);

        Assert.Single(result);
        Assert.Equal("Shree Gajanan store", result[0].CustomerName);
        Assert.Equal(text, result[0].Text);
    }

    [Fact]
    public void TwentyShopsInOneTextSplitsIntoTwentyOrders()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 1; i <= 20; i++)
        {
            sb.AppendLine($"{i}. Shop {i} Kirana - 98200112{i:D2}");
            sb.AppendLine($"Item A {i}");
            sb.AppendLine($"Item B {i + 1}");
            sb.AppendLine();
        }

        var text = sb.ToString();
        var result = MultiOrderSplitter.Split(text);

        Assert.Equal(20, result.Count);

        for (int i = 0; i < 20; i++)
        {
            int shopNum = i + 1;
            Assert.Contains($"Shop {shopNum} Kirana", result[i].CustomerName);
            Assert.Equal($"98200112{shopNum:D2}", result[i].CustomerPhone);
            Assert.Contains($"Item A {shopNum}", result[i].Text);
            Assert.Contains($"Item B {shopNum + 1}", result[i].Text);
        }
    }

    [Fact]
    public void SeparatorLinesSplitOrdersCleanly()
    {
        var text = @"Laxmi Store, Chembur
Parle G 5
Good day 2
-------------------
Balaji Kirana - 9820112233
Kurkure 10
Lays 5
===================
Jai Hind Traders
Fortune oil 2
Aashirvaad 5";

        var result = MultiOrderSplitter.Split(text);

        Assert.Equal(3, result.Count);
        Assert.Equal("Laxmi Store, Chembur", result[0].CustomerName);
        Assert.Equal("Balaji Kirana", result[1].CustomerName);
        Assert.Equal("9820112233", result[1].CustomerPhone);
        Assert.Equal("Jai Hind Traders", result[2].CustomerName);
    }

    [Fact]
    public void WhatsAppBoldHeadersSplitOrders()
    {
        var text = @"*Ganesh Traders*
Sugar 50kg 2
Oil 15L 1

*Om Sai Kirana - 9811223344*
Atta 10kg 5
Rice 25kg 2";

        var result = MultiOrderSplitter.Split(text);

        Assert.Equal(2, result.Count);
        Assert.Equal("Ganesh Traders", result[0].CustomerName);
        Assert.Equal("Om Sai Kirana", result[1].CustomerName);
        Assert.Equal("9811223344", result[1].CustomerPhone);
    }

    [Fact]
    public void PartyPrefixHeadersSplitOrders()
    {
        var text = @"Party: Laxmi Store
Parle G 5 box

Party: Balaji Kirana
Kurkure 10 pkt";

        var result = MultiOrderSplitter.Split(text);

        Assert.Equal(2, result.Count);
        Assert.Equal("Laxmi Store", result[0].CustomerName);
        Assert.Equal("Balaji Kirana", result[1].CustomerName);
    }
}
