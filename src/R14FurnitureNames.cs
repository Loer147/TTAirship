using System.Globalization;

namespace TTAirship;

internal static class R14FurnitureNames
{
    const string Prefix="TTAirship.Furnishing.";
    internal static string Key(int id)=>Prefix+id.ToString(CultureInfo.InvariantCulture);

    internal static bool TryLocalize(string key,out string value)
    {
        value="";
        if(!key.StartsWith(Prefix,StringComparison.Ordinal) ||
           !int.TryParse(key.AsSpan(Prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out int id) ||
           id<=0 || id>R14Interior.Art.Value.Items.Length)return false;
        value=R14Interior.Get(id).DisplayLabel();
        return true;
    }

    // Keep room names, asset identifiers and saved instance names out of display text.
    internal static string English(int id,string label)=>label switch {
        "stove"=>"Stove", "kitchen_sink"=>"Kitchen sink", "pot"=>"Cooking pot",
        "kettle"=>"Kettle", "bread_board"=>"Cutting board", "wood_spoon"=>"Wooden spoon",
        "meal_bowl"=>"Bowl", "tin"=>"Tin", "wall_shelf"=>"Wall shelf", "mug"=>"Mug",
        "porcelain_bowl"=>"Porcelain bowl", "serve_plate"=>"Serving plate", "jug"=>"Clay jug",
        "basket"=>"Basket", "towelrack"=>"Towel rail", "towel"=>"Towel", "desk_lamp"=>"Desk lamp",
        "tools"=>"Tools", "paper"=>"Paper", "stool"=>"Stool", "toolbox_small"=>"Small toolbox",
        "books"=>"Books", "book_closed_b" or "book"=>"Book", "CONTAINER_Fridge"=>"Refrigerator",
        "rug_g" or "rug_p"=>"Rug", "table_square"=>"Square table", "chair"=>"Dining chair",
        "blue_cup"=>"Blue cup", "meal_plate"=>"Porcelain plate", "meal_cup"=>"Cup",
        "syrup"=>"Syrup", "lantern"=>"Storm lantern", "couch"=>"Sofa", "armchair"=>"Armchair",
        "coffee_table"=>"Coffee table", "dresser"=>"Dresser", "tv"=>"Television", "radio"=>"Radio",
        "flowers"=>"Flower arrangement", "picture"=>"Framed picture", "photo"=>"Photograph",
        "nightstand"=>"Nightstand", "bed_king"=>"Double bed", "lamp"=>"Table lamp", "wardrobe"=>"Wardrobe",
        _=>id switch {
            17=>"Porcelain serving plate", 18=>"Stack of porcelain serving plates", 19=>"Metal workbench",
            74=>"Bedside book", 75=>"Earthenware jug", 76=>"Open book", 77=>"Navigation globe",
            78=>"Blue clothbound book", 79=>"Sewing kit", 80=>"Old suitcase", 81=>"Dressing mirror",
            82=>"Dreamcatcher", 83=>"Wooden plant stand", 84=>"Vase of flowers", 85=>"Wall shelf",
            86=>"Enamel bathtub", 87=>"Showerhead and taps", 88=>"Corner shower curtain rod",
            89=>"Half-open shower curtain", 90=>"Toilet", 91=>"Bathroom vanity", 92=>"Medicine cabinet",
            93=>"Soap dish", 94=>"Toothbrush cup", 95=>"Hand towel", 96=>"Wooden towel cupboard",
            97=>"Toiletry bottles", 98=>"Medicine bottle", 99=>"Changing bench", 100=>"Bath towel",
            101=>"Enamel kettle", 102=>"Spare bandages", 103=>"Bathroom mirror", 104=>"Four-bulb vanity light",
            105=>"Russet herringbone runner", 106=>"Woven bath mat", 107=>"Small flower vase",
            >=108 and <=110=>"Stacked bath towel", 111 or 112=>"Spare hand towel",
            113 or 114=>"Dry bath towel", 115=>"Laundry hamper", 116 or 117=>"Cotton towel",
            118=>"Draped towel", 119=>"Light wood shelf", 120=>"Candle saucer", 121=>"Candle",
            122 or 123=>"Spare washcloth", 124=>"Slippers", 125=>"Low wooden stool", 126=>"Tissue box",
            127=>"Washing machine", 128=>"Clothes dryer", 129=>"Emergency lamp shelf", 130=>"Spare kerosene lantern",
            131=>"Linen cupboard", 132=>"Flowers in a ceramic vase", >=133 and <=135=>"Folded bath towel",
            136=>"Meadow landscape", 137=>"Crew dresser", 138=>"Crew cubby shelf", 139=>"Mechanic's drawer cabinet",
            140=>"Spare parts shelves", 141 or 152=>"Shift logbook", 142=>"Wooden toolbox", 143=>"Work rag",
            144=>"Metal parts box", 145=>"Instrument case", 146=>"Crew wall rack", 147=>"Mechanic's wall rack",
            148=>"Hacksaw", 149=>"Hammer", 150=>"Fine tools", 151=>"Prybar", 153=>"Lidded parts box",
            154=>"Chart cabinet", 155=>"Navigation globe", 156=>"Metal chart box", >=157 and <=164=>"Navigation reference book",
            >=165 and <=167=>"Navigation manual", 168=>"File box", 169=>"Metal shelving unit",
            170=>"Coiled rope", 171=>"Spare battery", 172=>"Flashlight", 173=>"Plant in a wooden tub",
            174=>"Plant in a ceramic pot", 175=>"Framed mining landscape", _=>label
        }
    };
}
